using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Tasks.Tool
{
    internal static partial class TaskDocumentSolutionDocs
    {
        private static readonly Dictionary<int, string> WebResourceTypeMap = new Dictionary<int, string>
        {
            [1] = "HTML",
            [2] = "CSS",
            [3] = "JavaScript",
            [4] = "XML",
            [5] = "PNG",
            [6] = "JPG",
            [7] = "GIF",
            [8] = "Silverlight (XAP)",
            [9] = "XSL",
            [10] = "ICO",
            [11] = "SVG",
            [12] = "RESX"
        };

        private static readonly Dictionary<int, string> PluginStageMap = new Dictionary<int, string>
        {
            [10] = "PreValidation",
            [20] = "PreOperation",
            [30] = "MainOperation",
            [40] = "PostOperation"
        };

        private static readonly Dictionary<int, string> PluginModeMap = new Dictionary<int, string>
        {
            [0] = "Sync",
            [1] = "Async"
        };

        private static readonly Dictionary<int, string> PluginImageTypeMap = new Dictionary<int, string>
        {
            [0] = "PreImage",
            [1] = "PostImage",
            [2] = "Both"
        };

        private static readonly Dictionary<int, string> PluginIsolationMap = new Dictionary<int, string>
        {
            [1] = "None",
            [2] = "Sandbox",
            [3] = "External"
        };

        private static readonly Dictionary<int, string> ReportTypeMap = new Dictionary<int, string>
        {
            [1] = "SSRS (RDL)",
            [2] = "Other File",
            [3] = "Link"
        };

        private static readonly Dictionary<int, string> CanvasAppTypeMap = new Dictionary<int, string>
        {
            [0] = "Canvas App",
            [1] = "Component Library",
            [2] = "Custom Page"
        };

        // ── 5. Apps.md (Model-Driven Apps & SiteMap) ──────────────────────────────────

        private static void GenerateApps(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            IReadOnlyList<string> solutionEntities,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var apps = FetchSolutionApps(service, solutions);
            summary.AppsCount = apps.Count;
            if (apps.Count == 0)
                return;

            var solutionEntitySet = new HashSet<string>(solutionEntities ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            var sb = new StringBuilder();
            sb.Append($"# Model-Driven Apps & SiteMap — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");

            sb.Append($"## Apps Overview{NEW_LINE}");
            sb.Append($"<details><summary>Apps Overview ({apps.Count})</summary>{NEW_LINE}{NEW_LINE}");
            sb.Append($"|**#**|**Name**|**Unique Name**|**URL Suffix**|**Security Roles**|**Description**|{NEW_LINE}");
            sb.Append($"|:-:|:-|:-|:-|:-|:-|{NEW_LINE}");
            for (var i = 0; i < apps.Count; i++)
            {
                var app = apps[i];
                var anchor = ToMarkdownAnchor(app.Name);
                var rolesCell = app.SecurityRoles.Count > 0
                    ? string.Join(", ", app.SecurityRoles.Select(EscapeCell))
                    : "—";
                var urlCell = string.IsNullOrWhiteSpace(app.Url) ? "—" : $"`{EscapeCell(app.Url)}`";
                sb.Append($"|{i + 1}|[{EscapeCell(app.Name)}](#{anchor})|`{EscapeCell(app.UniqueName)}`|{urlCell}|{rolesCell}|{EscapeCell(app.Description)}|{NEW_LINE}");
            }
            sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");

            foreach (var app in apps)
            {
                var items = !string.IsNullOrWhiteSpace(app.SiteMapXml) ? ParseSiteMapXml(app.SiteMapXml) : new List<SiteMapSubAreaRow>();
                sb.Append($"## {EscapeCell(app.Name)}{NEW_LINE}");
                sb.Append($"<details><summary>{EscapeCell(app.Name)} ({items.Count} subareas)</summary>{NEW_LINE}{NEW_LINE}");
                if (!string.IsNullOrWhiteSpace(app.Description))
                    sb.Append($"> {EscapeCell(app.Description)}{NEW_LINE}{NEW_LINE}");

                if (items.Count > 0)
                {
                    sb.Append($"### SiteMap ({items.Count} subareas){NEW_LINE}");
                    sb.Append($"|**Area**|**Group**|**SubArea**|**Target**|{NEW_LINE}");
                    sb.Append($"|:-|:-|:-|:-|{NEW_LINE}");
                    foreach (var item in items)
                    {
                        var targetCell = FormatSiteMapTarget(item, solutionEntitySet);
                        sb.Append($"|{EscapeCell(item.Area)}|{EscapeCell(item.Group)}|{EscapeCell(item.SubArea)}|{targetCell}|{NEW_LINE}");
                    }
                    sb.Append(NEW_LINE);
                }
                sb.Append($"</details>{NEW_LINE}{NEW_LINE}");
            }

            WriteDocFile(Path.Combine(folder, AppsFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(AppsFileName);
            SpectreLog.ActionWithLevel1("Generated", AppsFileName);
        }

        private static string FormatSiteMapTarget(SiteMapSubAreaRow item, HashSet<string> solutionEntitySet)
        {
            if (!string.IsNullOrWhiteSpace(item.Entity))
            {
                return solutionEntitySet.Contains(item.Entity)
                    ? $"Table: [{item.Entity}]({item.Entity}.md)"
                    : $"Table: `{item.Entity}`";
            }
            if (!string.IsNullOrWhiteSpace(item.Page))
                return $"Custom Page: `{EscapeCell(item.Page)}`";
            if (!string.IsNullOrWhiteSpace(item.DefaultDashboard))
                return $"Dashboard: `{EscapeCell(item.DefaultDashboard)}`";
            if (!string.IsNullOrWhiteSpace(item.Url))
                return $"URL: `{EscapeCell(item.Url)}`";
            return "—";
        }

        internal static List<SiteMapSubAreaRow> ParseSiteMapXml(string siteMapXml)
        {
            var rows = new List<SiteMapSubAreaRow>();
            if (string.IsNullOrWhiteSpace(siteMapXml)) return rows;
            try
            {
                var doc = XDocument.Parse(siteMapXml);
                foreach (var area in doc.Descendants().Where(e => e.Name.LocalName == "Area"))
                {
                    var areaTitle = ExtractSiteMapTitle(area) ?? (string)area.Attribute("Id") ?? "(Area)";
                    foreach (var grp in area.Elements().Where(e => e.Name.LocalName == "Group"))
                    {
                        var groupTitle = ExtractSiteMapTitle(grp) ?? (string)grp.Attribute("Id") ?? "(Group)";
                        foreach (var sub in grp.Elements().Where(e => e.Name.LocalName == "SubArea"))
                        {
                            var subTitle = ExtractSiteMapTitle(sub) ?? (string)sub.Attribute("Entity") ?? (string)sub.Attribute("Id") ?? "(SubArea)";
                            rows.Add(new SiteMapSubAreaRow
                            {
                                Area = areaTitle,
                                Group = groupTitle,
                                SubArea = subTitle,
                                Entity = (string)sub.Attribute("Entity") ?? string.Empty,
                                Url = (string)sub.Attribute("Url") ?? string.Empty,
                                Page = (string)sub.Attribute("Page") ?? string.Empty,
                                DefaultDashboard = (string)sub.Attribute("DefaultDashboard") ?? string.Empty
                            });
                        }
                    }
                }
            }
            catch { /* invalid sitemap xml */ }
            return rows;
        }

        private static string ExtractSiteMapTitle(XElement element)
        {
            var titles = element.Elements().FirstOrDefault(e => e.Name.LocalName == "Titles");
            var titleEl = titles?.Elements().FirstOrDefault(e => e.Name.LocalName == "Title");
            var title = (string)titleEl?.Attribute("Title");
            if (!string.IsNullOrWhiteSpace(title)) return title.Trim();
            var attrTitle = (string)element.Attribute("Title");
            return !string.IsNullOrWhiteSpace(attrTitle) ? attrTitle.Trim() : null;
        }

        private static List<AppDocRow> FetchSolutionApps(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<AppDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""appmodule"">
    <attribute name=""appmoduleid"" />
    <attribute name=""appmoduleidunique"" />
    <attribute name=""name"" />
    <attribute name=""uniquename"" />
    <attribute name=""url"" />
    <attribute name=""description"" />
    <order attribute=""name"" />
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""appmoduleid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
                var result = service.RetrieveMultiple(new FetchExpression(fetchXml));
                var seen = new HashSet<Guid>();
                foreach (var e in result.Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("appmoduleid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;
                    rows.Add(new AppDocRow
                    {
                        Id = id,
                        UniqueId = e.GetAttributeValue<Guid?>("appmoduleidunique") ?? id,
                        Name = e.GetAttributeValue<string>("name") ?? e.GetAttributeValue<string>("uniquename") ?? "(unnamed)",
                        UniqueName = e.GetAttributeValue<string>("uniquename") ?? string.Empty,
                        Url = e.GetAttributeValue<string>("url") ?? string.Empty,
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    });
                }

                // Fetch SiteMaps linked via appmodulecomponent (componenttype = 62)
                if (rows.Count > 0)
                {
                    var uniqueIds = rows.Select(r => r.UniqueId).Where(g => g != Guid.Empty).Distinct().ToList();
                    var appIdMap = rows.ToDictionary(r => r.UniqueId, r => r);

                    try
                    {
                        var valuesXml = string.Join("", uniqueIds.Select(id => $"<value>{id}</value>"));
                        var compFetch = $@"<fetch>
  <entity name=""appmodulecomponent"">
    <attribute name=""appmoduleidunique"" />
    <attribute name=""objectid"" />
    <filter>
      <condition attribute=""componenttype"" operator=""eq"" value=""62"" />
      <condition attribute=""appmoduleidunique"" operator=""in"">
        {valuesXml}
      </condition>
    </filter>
  </entity>
</fetch>";
                        var compResult = service.RetrieveMultiple(new FetchExpression(compFetch));
                        var siteMapToApps = new Dictionary<Guid, List<AppDocRow>>();
                        foreach (var c in compResult.Entities)
                        {
                            var appRef = c.GetAttributeValue<EntityReference>("appmoduleidunique");
                            var smId = c.GetAttributeValue<Guid?>("objectid") ?? Guid.Empty;
                            if (appRef != null && smId != Guid.Empty && appIdMap.TryGetValue(appRef.Id, out var app))
                            {
                                if (!siteMapToApps.TryGetValue(smId, out var list))
                                {
                                    list = new List<AppDocRow>();
                                    siteMapToApps[smId] = list;
                                }
                                list.Add(app);
                            }
                        }

                        if (siteMapToApps.Count > 0)
                        {
                            var smValues = string.Join("", siteMapToApps.Keys.Select(id => $"<value>{id}</value>"));
                            var smFetch = $@"<fetch>
  <entity name=""sitemap"">
    <attribute name=""sitemapid"" />
    <attribute name=""sitemapxml"" />
    <filter>
      <condition attribute=""sitemapid"" operator=""in"">
        {smValues}
      </condition>
    </filter>
  </entity>
</fetch>";
                            foreach (var sm in service.RetrieveMultiple(new FetchExpression(smFetch)).Entities)
                            {
                                var smId = sm.Id != Guid.Empty ? sm.Id : sm.GetAttributeValue<Guid>("sitemapid");
                                var xml = sm.GetAttributeValue<string>("sitemapxml");
                                if (siteMapToApps.TryGetValue(smId, out var targetApps) && !string.IsNullOrWhiteSpace(xml))
                                {
                                    foreach (var app in targetApps)
                                        app.SiteMapXml = xml;
                                }
                            }
                        }
                    }
                    catch { /* best-effort sitemap fetch */ }

                    // Fetch App Security Roles via appmoduleroles
                    try
                    {
                        var appIds = rows.Select(r => r.Id).Where(g => g != Guid.Empty).Distinct().ToList();
                        var appById = rows.ToDictionary(r => r.Id, r => r);
                        var valuesXml = string.Join("", appIds.Select(id => $"<value>{id}</value>"));
                        var roleFetch = $@"<fetch>
  <entity name=""appmoduleroles"">
    <attribute name=""appmoduleid"" />
    <link-entity name=""role"" from=""roleid"" to=""roleid"" alias=""r"">
      <attribute name=""name"" />
    </link-entity>
    <filter>
      <condition attribute=""appmoduleid"" operator=""in"">
        {valuesXml}
      </condition>
    </filter>
  </entity>
</fetch>";
                        foreach (var ar in service.RetrieveMultiple(new FetchExpression(roleFetch)).Entities)
                        {
                            var appId = ar.GetAttributeValue<Guid?>("appmoduleid") ?? Guid.Empty;
                            var roleName = ar.GetAttributeValue<AliasedValue>("r.name")?.Value?.ToString();
                            if (appId != Guid.Empty && !string.IsNullOrWhiteSpace(roleName) && appById.TryGetValue(appId, out var app))
                            {
                                if (!app.SecurityRoles.Contains(roleName, StringComparer.OrdinalIgnoreCase))
                                    app.SecurityRoles.Add(roleName);
                            }
                        }
                        foreach (var app in rows)
                            app.SecurityRoles.Sort(StringComparer.OrdinalIgnoreCase);
                    }
                    catch { /* best-effort app roles fetch */ }
                }
            }
            catch { /* best-effort apps fetch */ }
            return rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ── 6. WebResources.md (Web Resources & Form JS Event Bindings) ───────────────

        private static void GenerateWebResources(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            IReadOnlyList<string> solutionEntities,
            IReadOnlyDictionary<string, EntityMetadata> metadataDict,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var resources = FetchSolutionWebResources(service, solutions);
            summary.WebResourcesCount = resources.Count;
            if (resources.Count == 0)
                return;

            var bindings = FetchFormScriptBindings(service, solutionEntities, metadataDict);
            var solutionEntitySet = new HashSet<string>(solutionEntities ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            var sb = new StringBuilder();
            sb.Append($"# Web Resources & Client-Side Scripts — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");

            var byType = resources.GroupBy(r => r.Type).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            sb.Append($"> **Total:** {resources.Count} ({string.Join(" · ", byType.Select(g => $"{g.Key}: {g.Count()}"))})");
            if (bindings.Count > 0)
                sb.Append($" · **Form Event Bindings:** {bindings.Count}");
            sb.Append($"{NEW_LINE}{NEW_LINE}");

            if (bindings.Count > 0)
            {
                sb.Append($"## Form Event Bindings{NEW_LINE}");
                sb.Append($"<details><summary>Form Event Bindings ({bindings.Count})</summary>{NEW_LINE}{NEW_LINE}");
                sb.Append($"|**#**|**Entity**|**Form**|**Event**|**Library**|**Function**|**Enabled**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|:-|:-:|{NEW_LINE}");
                for (var i = 0; i < bindings.Count; i++)
                {
                    var b = bindings[i];
                    var entLink = solutionEntitySet.Contains(b.EntityName) ? $"[{b.EntityName}]({b.EntityName}.md)" : $"`{b.EntityName}`";
                    var enabledIcon = b.Enabled ? "✅" : "⬜";
                    sb.Append($"|{i + 1}|{entLink}|{EscapeCell(b.FormName)}|`{EscapeCell(b.EventName)}`|`{EscapeCell(b.LibraryName)}`|`{EscapeCell(b.FunctionName)}`|{enabledIcon}|{NEW_LINE}");
                }
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");
            }

            sb.Append($"## All Web Resources{NEW_LINE}");
            sb.Append($"<details><summary>All Web Resources ({resources.Count})</summary>{NEW_LINE}{NEW_LINE}");
            sb.Append($"|**#**|**Name**|**Display Name**|**Type**|**Description**|{NEW_LINE}");
            sb.Append($"|:-:|:-|:-|:-|:-|{NEW_LINE}");
            for (var i = 0; i < resources.Count; i++)
            {
                var r = resources[i];
                sb.Append($"|{i + 1}|`{EscapeCell(r.Name)}`|{EscapeCell(r.DisplayName)}|`{r.Type}`|{EscapeCell(r.Description)}|{NEW_LINE}");
            }
            sb.Append($"{NEW_LINE}</details>{NEW_LINE}");

            WriteDocFile(Path.Combine(folder, WebResourcesFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(WebResourcesFileName);
            SpectreLog.ActionWithLevel1("Generated", WebResourcesFileName);
        }

        private static List<WebResourceDocRow> FetchSolutionWebResources(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<WebResourceDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""webresource"">
    <attribute name=""webresourceid"" />
    <attribute name=""name"" />
    <attribute name=""displayname"" />
    <attribute name=""webresourcetype"" />
    <attribute name=""description"" />
    <order attribute=""name"" />
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""webresourceid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
                var result = service.RetrieveMultiple(new FetchExpression(fetchXml));
                var seen = new HashSet<Guid>();
                foreach (var e in result.Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("webresourceid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;
                    var typeVal = e.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? -1;
                    var typeLabel = WebResourceTypeMap.TryGetValue(typeVal, out var mapped) ? mapped : typeVal.ToString();
                    rows.Add(new WebResourceDocRow
                    {
                        Name = e.GetAttributeValue<string>("name") ?? string.Empty,
                        DisplayName = e.GetAttributeValue<string>("displayname") ?? string.Empty,
                        Type = typeLabel,
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    });
                }
            }
            catch { /* best-effort webresource fetch */ }
            return rows.OrderBy(r => r.Type, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static List<FormScriptBindingRow> ParseFormXmlBindings(string entityName, string formName, string formXml)
        {
            var bindings = new List<FormScriptBindingRow>();
            if (string.IsNullOrWhiteSpace(formXml)) return bindings;
            try
            {
                var doc = XDocument.Parse(formXml);
                foreach (var ev in doc.Descendants().Where(e => e.Name.LocalName == "event"))
                {
                    var evName = (string)ev.Attribute("name") ?? string.Empty;
                    var attr = (string)ev.Attribute("attribute");
                    var fullEvent = !string.IsNullOrWhiteSpace(attr) ? $"{evName} ({attr})" : evName;
                    foreach (var handler in ev.Descendants().Where(e => e.Name.LocalName == "Handler"))
                    {
                        var lib = (string)handler.Attribute("libraryName") ?? string.Empty;
                        var fn = (string)handler.Attribute("functionName") ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(lib) && string.IsNullOrWhiteSpace(fn)) continue;
                        var enabledStr = (string)handler.Attribute("enabled");
                        var enabled = !string.Equals(enabledStr, "false", StringComparison.OrdinalIgnoreCase);
                        bindings.Add(new FormScriptBindingRow
                        {
                            EntityName = entityName,
                            FormName = formName,
                            EventName = fullEvent,
                            LibraryName = lib,
                            FunctionName = fn,
                            Enabled = enabled
                        });
                    }
                }
            }
            catch { /* invalid formxml */ }
            return bindings;
        }

        private static List<FormScriptBindingRow> FetchFormScriptBindings(
            IOrganizationService service,
            IReadOnlyList<string> solutionEntities,
            IReadOnlyDictionary<string, EntityMetadata> metadataDict)
        {
            var bindings = new List<FormScriptBindingRow>();
            if (solutionEntities == null || solutionEntities.Count == 0) return bindings;
            var solSet = new HashSet<string>(solutionEntities, StringComparer.OrdinalIgnoreCase);
            try
            {
                var fetchXml = @"<fetch>
  <entity name=""systemform"">
    <attribute name=""name"" />
    <attribute name=""objecttypecode"" />
    <attribute name=""formxml"" />
    <filter>
      <condition attribute=""formactivationstate"" operator=""eq"" value=""1"" />
      <condition attribute=""type"" operator=""in"">
        <value>2</value>
        <value>7</value>
      </condition>
    </filter>
  </entity>
</fetch>";
                var result = service.RetrieveMultiple(new FetchExpression(fetchXml));
                foreach (var e in result.Entities)
                {
                    var otc = e.GetAttributeValue<string>("objecttypecode");
                    if (string.IsNullOrWhiteSpace(otc)) continue;
                    string entityName = otc;
                    if (metadataDict != null && metadataDict.TryGetValue(otc.ToLowerInvariant(), out var meta))
                        entityName = meta.LogicalName;
                    if (!solSet.Contains(entityName)) continue;

                    var formName = e.GetAttributeValue<string>("name") ?? string.Empty;
                    var formXml = e.GetAttributeValue<string>("formxml");
                    bindings.AddRange(ParseFormXmlBindings(entityName, formName, formXml));
                }
            }
            catch { /* best-effort formxml fetch */ }
            return bindings
                .OrderBy(b => b.EntityName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(b => b.FormName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(b => b.EventName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(b => b.FunctionName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // ── 7. PluginSteps.md (Registered Assemblies, Steps & Images) ─────────────────

        private static void GeneratePluginSteps(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            IReadOnlyList<string> solutionEntities,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var assemblies = FetchSolutionPluginAssemblies(service, solutions);
            var steps = FetchSolutionPluginSteps(service, solutions);
            summary.PluginAssembliesCount = assemblies.Count;
            summary.PluginStepsCount = steps.Count;
            if (assemblies.Count == 0 && steps.Count == 0)
                return;

            var solutionEntitySet = new HashSet<string>(solutionEntities ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            var sb = new StringBuilder();
            sb.Append($"# Registered Plugin Assemblies & Steps — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");
            sb.Append($"> **Assemblies:** {assemblies.Count} · **Registered Steps:** {steps.Count}{NEW_LINE}{NEW_LINE}");

            if (assemblies.Count > 0)
            {
                sb.Append($"## Plugin Assemblies{NEW_LINE}");
                sb.Append($"<details><summary>Plugin Assemblies ({assemblies.Count})</summary>{NEW_LINE}{NEW_LINE}");
                sb.Append($"|**#**|**Assembly Name**|**Version**|**Isolation**|**Description**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|{NEW_LINE}");
                for (var i = 0; i < assemblies.Count; i++)
                {
                    var a = assemblies[i];
                    sb.Append($"|{i + 1}|`{EscapeCell(a.Name)}`|`{EscapeCell(a.Version)}`|`{a.Isolation}`|{EscapeCell(a.Description)}|{NEW_LINE}");
                }
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");
            }

            if (steps.Count > 0)
            {
                sb.Append($"## Registered Steps{NEW_LINE}");
                sb.Append($"<details><summary>Registered Steps ({steps.Count})</summary>{NEW_LINE}{NEW_LINE}");
                var grouped = steps
                    .GroupBy(s => string.IsNullOrWhiteSpace(s.PrimaryEntity) || s.PrimaryEntity.Equals("none", StringComparison.OrdinalIgnoreCase) ? "(Global / Unbound)" : s.PrimaryEntity)
                    .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

                foreach (var group in grouped)
                {
                    var header = solutionEntitySet.Contains(group.Key) ? $"[{group.Key}]({group.Key}.md)" : group.Key;
                    sb.Append($"### {header} ({group.Count()}){NEW_LINE}");
                    sb.Append($"|**#**|**Message**|**Stage**|**Mode**|**Rank**|**Plugin Type**|**Filtering Attributes**|**Images**|**Status**|{NEW_LINE}");
                    sb.Append($"|:-:|:-|:-|:-|:-:|:-|:-|:-|:-:|{NEW_LINE}");
                    var idx = 1;
                    foreach (var s in group
                        .OrderBy(x => x.StageCode)
                        .ThenBy(x => x.ModeCode)
                        .ThenBy(x => x.Rank)
                        .ThenBy(x => x.Message, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.PluginTypeName, StringComparer.OrdinalIgnoreCase))
                    {
                        var attrs = string.IsNullOrWhiteSpace(s.FilteringAttributes)
                            ? "—"
                            : string.Join(", ", s.FilteringAttributes.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(a => $"`{a.Trim()}`"));
                        var imgs = s.Images.Count > 0 ? string.Join("<br/>", s.Images) : "—";
                        var statusIcon = s.IsEnabled ? "✅" : "⬜";
                        sb.Append($"|{idx}|`{EscapeCell(s.Message)}`|`{s.Stage}`|`{s.Mode}`|{s.Rank}|`{EscapeCell(s.PluginTypeName)}`|{attrs}|{imgs}|{statusIcon}|{NEW_LINE}");
                        idx++;
                    }
                    sb.Append(NEW_LINE);
                }
                sb.Append($"</details>{NEW_LINE}");
            }

            WriteDocFile(Path.Combine(folder, PluginStepsFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(PluginStepsFileName);
            SpectreLog.ActionWithLevel1("Generated", PluginStepsFileName);
        }

        private static List<PluginAssemblyDocRow> FetchSolutionPluginAssemblies(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<PluginAssemblyDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""pluginassembly"">
    <attribute name=""pluginassemblyid"" />
    <attribute name=""name"" />
    <attribute name=""version"" />
    <attribute name=""isolationmode"" />
    <attribute name=""description"" />
    <order attribute=""name"" />
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""pluginassemblyid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
                var seen = new HashSet<Guid>();
                foreach (var e in service.RetrieveMultiple(new FetchExpression(fetchXml)).Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("pluginassemblyid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;
                    var isoVal = e.GetAttributeValue<OptionSetValue>("isolationmode")?.Value ?? 2;
                    rows.Add(new PluginAssemblyDocRow
                    {
                        Name = e.GetAttributeValue<string>("name") ?? string.Empty,
                        Version = e.GetAttributeValue<string>("version") ?? string.Empty,
                        Isolation = PluginIsolationMap.TryGetValue(isoVal, out var iso) ? iso : isoVal.ToString(),
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    });
                }
            }
            catch { /* best-effort plugin assembly fetch */ }
            return rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<PluginStepDocRow> FetchSolutionPluginSteps(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<PluginStepDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""sdkmessageprocessingstep"">
    <attribute name=""sdkmessageprocessingstepid"" />
    <attribute name=""name"" />
    <attribute name=""stage"" />
    <attribute name=""mode"" />
    <attribute name=""rank"" />
    <attribute name=""filteringattributes"" />
    <attribute name=""statecode"" />
    <link-entity name=""sdkmessage"" from=""sdkmessageid"" to=""sdkmessageid"" alias=""msg"" link-type=""outer"">
      <attribute name=""name"" />
    </link-entity>
    <link-entity name=""sdkmessagefilter"" from=""sdkmessagefilterid"" to=""sdkmessagefilterid"" alias=""flt"" link-type=""outer"">
      <attribute name=""primaryobjecttypecode"" />
    </link-entity>
    <link-entity name=""plugintype"" from=""plugintypeid"" to=""plugintypeid"" alias=""pt"" link-type=""outer"">
      <attribute name=""typename"" />
    </link-entity>
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""sdkmessageprocessingstepid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
                var seen = new HashSet<Guid>();
                var byId = new Dictionary<Guid, PluginStepDocRow>();
                foreach (var e in service.RetrieveMultiple(new FetchExpression(fetchXml)).Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("sdkmessageprocessingstepid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;

                    var stageVal = e.GetAttributeValue<OptionSetValue>("stage")?.Value ?? 40;
                    var modeVal = e.GetAttributeValue<OptionSetValue>("mode")?.Value ?? 0;
                    var stateVal = e.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0;
                    var row = new PluginStepDocRow
                    {
                        Id = id,
                        Name = e.GetAttributeValue<string>("name") ?? string.Empty,
                        Message = e.GetAttributeValue<AliasedValue>("msg.name")?.Value?.ToString() ?? string.Empty,
                        PrimaryEntity = e.GetAttributeValue<AliasedValue>("flt.primaryobjecttypecode")?.Value?.ToString() ?? string.Empty,
                        PluginTypeName = e.GetAttributeValue<AliasedValue>("pt.typename")?.Value?.ToString() ?? e.GetAttributeValue<string>("name") ?? string.Empty,
                        StageCode = stageVal,
                        Stage = PluginStageMap.TryGetValue(stageVal, out var st) ? st : stageVal.ToString(),
                        ModeCode = modeVal,
                        Mode = PluginModeMap.TryGetValue(modeVal, out var md) ? md : modeVal.ToString(),
                        Rank = e.GetAttributeValue<int?>("rank") ?? 1,
                        FilteringAttributes = e.GetAttributeValue<string>("filteringattributes") ?? string.Empty,
                        IsEnabled = stateVal == 0
                    };
                    rows.Add(row);
                    if (id != Guid.Empty) byId[id] = row;
                }

                if (byId.Count > 0)
                {
                    var valuesXml = string.Join("", byId.Keys.Select(id => $"<value>{id}</value>"));
                    var imgFetch = $@"<fetch>
  <entity name=""sdkmessageprocessingstepimage"">
    <attribute name=""sdkmessageprocessingstepid"" />
    <attribute name=""name"" />
    <attribute name=""entityalias"" />
    <attribute name=""imagetype"" />
    <attribute name=""attributes"" />
    <filter>
      <condition attribute=""sdkmessageprocessingstepid"" operator=""in"">
        {valuesXml}
      </condition>
    </filter>
  </entity>
</fetch>";
                    foreach (var img in service.RetrieveMultiple(new FetchExpression(imgFetch)).Entities)
                    {
                        var stepRef = img.GetAttributeValue<EntityReference>("sdkmessageprocessingstepid");
                        if (stepRef == null || !byId.TryGetValue(stepRef.Id, out var step)) continue;
                        var imgTypeVal = img.GetAttributeValue<OptionSetValue>("imagetype")?.Value ?? 0;
                        var imgType = PluginImageTypeMap.TryGetValue(imgTypeVal, out var it) ? it : imgTypeVal.ToString();
                        var alias = img.GetAttributeValue<string>("entityalias") ?? img.GetAttributeValue<string>("name") ?? imgType;
                        var attrs = img.GetAttributeValue<string>("attributes");
                        var attrSuffix = string.IsNullOrWhiteSpace(attrs) ? "(*)" : $"({attrs})";
                        step.Images.Add($"`{imgType}` {EscapeCell(alias)} `{EscapeCell(attrSuffix)}`");
                    }
                }
            }
            catch { /* best-effort plugin steps fetch */ }
            return rows;
        }

        // ── 8. ReportsAndDashboards.md (SSRS Reports, Dashboards, Canvas Apps / Pages) ─

        private static void GenerateReportsAndDashboards(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var reports = FetchSolutionReports(service, solutions);
            var dashboards = FetchSolutionDashboards(service, solutions);
            var canvasApps = FetchSolutionCanvasApps(service, solutions);

            summary.ReportsCount = reports.Count;
            summary.DashboardsCount = dashboards.Count;
            summary.CanvasAppsCount = canvasApps.Count;

            if (summary.TotalReportsAndDashboardsCount == 0)
                return;

            var sb = new StringBuilder();
            sb.Append($"# Reports, Dashboards & Custom Pages — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");
            var rdNav = new List<string>();
            if (reports.Count > 0) rdNav.Add($"[SSRS Reports ({reports.Count})](#ssrs-reports)");
            if (dashboards.Count > 0) rdNav.Add($"[Dashboards ({dashboards.Count})](#dashboards)");
            if (canvasApps.Count > 0) rdNav.Add($"[Canvas Apps & Custom Pages ({canvasApps.Count})](#canvas-apps--custom-pages)");
            if (rdNav.Count > 0)
                sb.Append($"- **Sections:** {string.Join(" · ", rdNav)}{NEW_LINE}{NEW_LINE}");

            if (reports.Count > 0)
            {
                sb.Append($"## SSRS Reports{NEW_LINE}");
                sb.Append($"<details><summary>SSRS Reports ({reports.Count})</summary>{NEW_LINE}{NEW_LINE}");
                sb.Append($"|**#**|**Name**|**File Name**|**Type**|**Description**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|{NEW_LINE}");
                for (var i = 0; i < reports.Count; i++)
                {
                    var r = reports[i];
                    var fileCell = string.IsNullOrWhiteSpace(r.FileName) ? "—" : $"`{EscapeCell(r.FileName)}`";
                    sb.Append($"|{i + 1}|{EscapeCell(r.Name)}|{fileCell}|`{r.Type}`|{EscapeCell(r.Description)}|{NEW_LINE}");
                }
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");
            }

            if (dashboards.Count > 0)
            {
                sb.Append($"## Dashboards{NEW_LINE}");
                sb.Append($"<details><summary>Dashboards ({dashboards.Count})</summary>{NEW_LINE}{NEW_LINE}");
                sb.Append($"|**#**|**Name**|**Type**|**Description**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|{NEW_LINE}");
                for (var i = 0; i < dashboards.Count; i++)
                {
                    var d = dashboards[i];
                    sb.Append($"|{i + 1}|{EscapeCell(d.Name)}|`{d.Type}`|{EscapeCell(d.Description)}|{NEW_LINE}");
                }
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");
            }

            if (canvasApps.Count > 0)
            {
                sb.Append($"## Canvas Apps & Custom Pages{NEW_LINE}");
                sb.Append($"<details><summary>Canvas Apps & Custom Pages ({canvasApps.Count})</summary>{NEW_LINE}{NEW_LINE}");
                sb.Append($"|**#**|**Display Name**|**Unique Name**|**Type**|**Description**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|{NEW_LINE}");
                for (var i = 0; i < canvasApps.Count; i++)
                {
                    var c = canvasApps[i];
                    sb.Append($"|{i + 1}|{EscapeCell(c.DisplayName)}|`{EscapeCell(c.Name)}`|`{c.Type}`|{EscapeCell(c.Description)}|{NEW_LINE}");
                }
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}");
            }

            WriteDocFile(Path.Combine(folder, ReportsAndDashboardsFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(ReportsAndDashboardsFileName);
            SpectreLog.ActionWithLevel1("Generated", ReportsAndDashboardsFileName);
        }

        private static List<ReportDocRow> FetchSolutionReports(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<ReportDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""report"">
    <attribute name=""reportid"" />
    <attribute name=""name"" />
    <attribute name=""filename"" />
    <attribute name=""reporttypecode"" />
    <attribute name=""description"" />
    <order attribute=""name"" />
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""reportid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
                var seen = new HashSet<Guid>();
                foreach (var e in service.RetrieveMultiple(new FetchExpression(fetchXml)).Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("reportid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;
                    var typeVal = e.GetAttributeValue<OptionSetValue>("reporttypecode")?.Value ?? 1;
                    rows.Add(new ReportDocRow
                    {
                        Name = e.GetAttributeValue<string>("name") ?? string.Empty,
                        FileName = e.GetAttributeValue<string>("filename") ?? string.Empty,
                        Type = ReportTypeMap.TryGetValue(typeVal, out var t) ? t : typeVal.ToString(),
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    });
                }
            }
            catch { /* best-effort report fetch */ }
            return rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<DashboardDocRow> FetchSolutionDashboards(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<DashboardDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""systemform"">
    <attribute name=""formid"" />
    <attribute name=""name"" />
    <attribute name=""type"" />
    <attribute name=""description"" />
    <filter>
      <condition attribute=""type"" operator=""in"">
        <value>0</value>
        <value>10</value>
      </condition>
    </filter>
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""formid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
                var seen = new HashSet<Guid>();
                foreach (var e in service.RetrieveMultiple(new FetchExpression(fetchXml)).Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("formid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;
                    var typeVal = e.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;
                    rows.Add(new DashboardDocRow
                    {
                        Name = e.GetAttributeValue<string>("name") ?? string.Empty,
                        Type = typeVal == 10 ? "Interactive Dashboard" : "Dashboard",
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    });
                }
            }
            catch { /* best-effort dashboard fetch */ }
            return rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<CanvasAppDocRow> FetchSolutionCanvasApps(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<CanvasAppDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""canvasapp"">
    <attribute name=""canvasappid"" />
    <attribute name=""name"" />
    <attribute name=""displayname"" />
    <attribute name=""canvasapptype"" />
    <attribute name=""description"" />
    <order attribute=""displayname"" />
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""canvasappid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
                var seen = new HashSet<Guid>();
                foreach (var e in service.RetrieveMultiple(new FetchExpression(fetchXml)).Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("canvasappid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;
                    var typeVal = e.GetAttributeValue<OptionSetValue>("canvasapptype")?.Value ?? 0;
                    rows.Add(new CanvasAppDocRow
                    {
                        Name = e.GetAttributeValue<string>("name") ?? string.Empty,
                        DisplayName = e.GetAttributeValue<string>("displayname") ?? e.GetAttributeValue<string>("name") ?? string.Empty,
                        Type = CanvasAppTypeMap.TryGetValue(typeVal, out var t) ? t : typeVal.ToString(),
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    });
                }
            }
            catch { /* best-effort canvasapp fetch */ }
            return rows.OrderBy(r => r.Type, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ── 9. FieldSecurityProfiles.md ───────────────────────────────────────────────

        private static void GenerateFieldSecurityProfiles(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            IReadOnlyList<string> solutionEntities,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var profiles = FetchSolutionFieldSecurityProfiles(service, solutions);
            summary.FieldSecurityProfilesCount = profiles.Count;
            if (profiles.Count == 0)
                return;

            var solutionEntitySet = new HashSet<string>(solutionEntities ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            var sb = new StringBuilder();
            sb.Append($"# Field Security Profiles — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");

            foreach (var p in profiles)
            {
                sb.Append($"## {EscapeCell(p.Name)}{NEW_LINE}");
                sb.Append($"<details><summary>{EscapeCell(p.Name)} ({p.Permissions.Count})</summary>{NEW_LINE}{NEW_LINE}");
                if (!string.IsNullOrWhiteSpace(p.Description))
                    sb.Append($"> {EscapeCell(p.Description)}{NEW_LINE}{NEW_LINE}");

                if (p.Permissions.Count > 0)
                {
                    sb.Append($"|**#**|**Entity**|**Column**|**Read**|**Create**|**Update**|{NEW_LINE}");
                    sb.Append($"|:-:|:-|:-|:-:|:-:|:-:|{NEW_LINE}");
                    for (var i = 0; i < p.Permissions.Count; i++)
                    {
                        var perm = p.Permissions[i];
                        var entCell = solutionEntitySet.Contains(perm.EntityName) ? $"[{perm.EntityName}]({perm.EntityName}.md)" : $"`{perm.EntityName}`";
                        sb.Append($"|{i + 1}|{entCell}|`{EscapeCell(perm.ColumnName)}`|{(perm.CanRead ? "✅" : "⬜")}|{(perm.CanCreate ? "✅" : "⬜")}|{(perm.CanUpdate ? "✅" : "⬜")}|{NEW_LINE}");
                    }
                }
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");
            }

            WriteDocFile(Path.Combine(folder, FieldSecurityProfilesFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(FieldSecurityProfilesFileName);
            SpectreLog.ActionWithLevel1("Generated", FieldSecurityProfilesFileName);
        }

        private static List<FieldSecurityProfileDocRow> FetchSolutionFieldSecurityProfiles(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<FieldSecurityProfileDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""fieldsecurityprofile"">
    <attribute name=""fieldsecurityprofileid"" />
    <attribute name=""name"" />
    <attribute name=""description"" />
    <order attribute=""name"" />
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""fieldsecurityprofileid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
                var seen = new HashSet<Guid>();
                var byId = new Dictionary<Guid, FieldSecurityProfileDocRow>();
                foreach (var e in service.RetrieveMultiple(new FetchExpression(fetchXml)).Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("fieldsecurityprofileid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;
                    var row = new FieldSecurityProfileDocRow
                    {
                        Id = id,
                        Name = e.GetAttributeValue<string>("name") ?? "(unnamed)",
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    };
                    rows.Add(row);
                    if (id != Guid.Empty) byId[id] = row;
                }

                if (byId.Count > 0)
                {
                    var valuesXml = string.Join("", byId.Keys.Select(id => $"<value>{id}</value>"));
                    var permFetch = $@"<fetch>
  <entity name=""fieldpermission"">
    <attribute name=""fieldsecurityprofileid"" />
    <attribute name=""entityname"" />
    <attribute name=""attributelogicalname"" />
    <attribute name=""canread"" />
    <attribute name=""cancreate"" />
    <attribute name=""canupdate"" />
    <filter>
      <condition attribute=""fieldsecurityprofileid"" operator=""in"">
        {valuesXml}
      </condition>
    </filter>
  </entity>
</fetch>";
                    foreach (var p in service.RetrieveMultiple(new FetchExpression(permFetch)).Entities)
                    {
                        var profRef = p.GetAttributeValue<EntityReference>("fieldsecurityprofileid");
                        if (profRef == null || !byId.TryGetValue(profRef.Id, out var prof)) continue;
                        prof.Permissions.Add(new FieldPermissionDocRow
                        {
                            EntityName = p.GetAttributeValue<string>("entityname") ?? string.Empty,
                            ColumnName = p.GetAttributeValue<string>("attributelogicalname") ?? string.Empty,
                            CanRead = (p.GetAttributeValue<OptionSetValue>("canread")?.Value ?? 0) == 4,
                            CanCreate = (p.GetAttributeValue<OptionSetValue>("cancreate")?.Value ?? 0) == 4,
                            CanUpdate = (p.GetAttributeValue<OptionSetValue>("canupdate")?.Value ?? 0) == 4
                        });
                    }
                    foreach (var prof in rows)
                    {
                        prof.Permissions.Sort((a, b) =>
                        {
                            var cmp = string.Compare(a.EntityName, b.EntityName, StringComparison.OrdinalIgnoreCase);
                            return cmp != 0 ? cmp : string.Compare(a.ColumnName, b.ColumnName, StringComparison.OrdinalIgnoreCase);
                        });
                    }
                }
            }
            catch { /* best-effort field security profile fetch */ }
            return rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ── 10. ConnectionReferences.md ───────────────────────────────────────────────

        private static void GenerateConnectionReferences(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var refs = FetchSolutionConnectionReferences(service, solutions);
            summary.ConnectionReferencesCount = refs.Count;
            if (refs.Count == 0)
                return;

            var sb = new StringBuilder();
            sb.Append($"# Connection References — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");
            sb.Append($"|**#**|**Logical Name**|**Display Name**|**Connector**|**Connected**|**Description**|{NEW_LINE}");
            sb.Append($"|:-:|:-|:-|:-|:-:|:-|{NEW_LINE}");

            for (var i = 0; i < refs.Count; i++)
            {
                var c = refs[i];
                var connectorShort = ShortenConnectorId(c.ConnectorId);
                sb.Append($"|{i + 1}|`{EscapeCell(c.LogicalName)}`|{EscapeCell(c.DisplayName)}|`{EscapeCell(connectorShort)}`|{(c.IsConnected ? "✅" : "⬜")}|{EscapeCell(c.Description)}|{NEW_LINE}");
            }

            WriteDocFile(Path.Combine(folder, ConnectionReferencesFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(ConnectionReferencesFileName);
            SpectreLog.ActionWithLevel1("Generated", ConnectionReferencesFileName);
        }

        private static string ShortenConnectorId(string connectorId)
        {
            if (string.IsNullOrWhiteSpace(connectorId)) return "—";
            var idx = connectorId.LastIndexOf('/');
            return idx >= 0 && idx < connectorId.Length - 1 ? connectorId.Substring(idx + 1) : connectorId;
        }

        private static List<ConnectionReferenceDocRow> FetchSolutionConnectionReferences(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<ConnectionReferenceDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""connectionreference"">
    <attribute name=""connectionreferenceid"" />
    <attribute name=""connectionreferencelogicalname"" />
    <attribute name=""connectionreferencedisplayname"" />
    <attribute name=""connectorid"" />
    <attribute name=""connectionid"" />
    <attribute name=""description"" />
    <order attribute=""connectionreferencelogicalname"" />
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""connectionreferenceid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
                var seen = new HashSet<Guid>();
                foreach (var e in service.RetrieveMultiple(new FetchExpression(fetchXml)).Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("connectionreferenceid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;
                    var connId = e.GetAttributeValue<string>("connectionid");
                    rows.Add(new ConnectionReferenceDocRow
                    {
                        LogicalName = e.GetAttributeValue<string>("connectionreferencelogicalname") ?? string.Empty,
                        DisplayName = e.GetAttributeValue<string>("connectionreferencedisplayname") ?? string.Empty,
                        ConnectorId = e.GetAttributeValue<string>("connectorid") ?? string.Empty,
                        IsConnected = !string.IsNullOrWhiteSpace(connId),
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    });
                }
            }
            catch { /* best-effort connection reference fetch */ }
            return rows.OrderBy(r => r.LogicalName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ── Internal row models ───────────────────────────────────────────────────────

        internal sealed class SiteMapSubAreaRow
        {
            public string Area { get; set; }
            public string Group { get; set; }
            public string SubArea { get; set; }
            public string Entity { get; set; }
            public string Url { get; set; }
            public string Page { get; set; }
            public string DefaultDashboard { get; set; }
        }

        private sealed class AppDocRow
        {
            public Guid Id { get; set; }
            public Guid UniqueId { get; set; }
            public string Name { get; set; }
            public string UniqueName { get; set; }
            public string Url { get; set; }
            public string Description { get; set; }
            public string SiteMapXml { get; set; }
            public List<string> SecurityRoles { get; } = new List<string>();
        }

        private sealed class WebResourceDocRow
        {
            public string Name { get; set; }
            public string DisplayName { get; set; }
            public string Type { get; set; }
            public string Description { get; set; }
        }

        internal sealed class FormScriptBindingRow
        {
            public string EntityName { get; set; }
            public string FormName { get; set; }
            public string EventName { get; set; }
            public string LibraryName { get; set; }
            public string FunctionName { get; set; }
            public bool Enabled { get; set; }
        }

        private sealed class PluginAssemblyDocRow
        {
            public string Name { get; set; }
            public string Version { get; set; }
            public string Isolation { get; set; }
            public string Description { get; set; }
        }

        private sealed class PluginStepDocRow
        {
            public Guid Id { get; set; }
            public string Name { get; set; }
            public string Message { get; set; }
            public string PrimaryEntity { get; set; }
            public string PluginTypeName { get; set; }
            public int StageCode { get; set; }
            public string Stage { get; set; }
            public int ModeCode { get; set; }
            public string Mode { get; set; }
            public int Rank { get; set; }
            public string FilteringAttributes { get; set; }
            public bool IsEnabled { get; set; }
            public List<string> Images { get; } = new List<string>();
        }

        private sealed class ReportDocRow
        {
            public string Name { get; set; }
            public string FileName { get; set; }
            public string Type { get; set; }
            public string Description { get; set; }
        }

        private sealed class DashboardDocRow
        {
            public string Name { get; set; }
            public string Type { get; set; }
            public string Description { get; set; }
        }

        private sealed class CanvasAppDocRow
        {
            public string Name { get; set; }
            public string DisplayName { get; set; }
            public string Type { get; set; }
            public string Description { get; set; }
        }

        private sealed class FieldSecurityProfileDocRow
        {
            public Guid Id { get; set; }
            public string Name { get; set; }
            public string Description { get; set; }
            public List<FieldPermissionDocRow> Permissions { get; } = new List<FieldPermissionDocRow>();
        }

        private sealed class FieldPermissionDocRow
        {
            public string EntityName { get; set; }
            public string ColumnName { get; set; }
            public bool CanRead { get; set; }
            public bool CanCreate { get; set; }
            public bool CanUpdate { get; set; }
        }

        private sealed class ConnectionReferenceDocRow
        {
            public string LogicalName { get; set; }
            public string DisplayName { get; set; }
            public string ConnectorId { get; set; }
            public bool IsConnected { get; set; }
            public string Description { get; set; }
        }
    }
}
