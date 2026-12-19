#nullable enable
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon
{
    /// <summary>
    /// Read-only reader for Dataverse published ribbon layers (ribbondiffs, ribboncommands, ribbonrules)
    /// and managed solution provenance / LocLabel resolution, avoiding mutating solution exports.
    /// </summary>
    internal static class RibbonLayerReader
    {
        private const string EntityToken = "{!EntityLogicalName}";
        private const string SystemSolution = "System";
        internal const string EmptyRibbonDiffXml = "<RibbonDiffXml><CustomActions /><Templates><RibbonTemplates Id=\"Mscrm.Templates\" /></Templates><CommandDefinitions /><RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions><LocLabels /></RibbonDiffXml>";

        internal static (bool Succeeded, List<(string Name, int ButtonCount)> Entities) TryListEntitiesWithUnmanagedRibbon(IOrganizationService? orgService)
        {
            if (orgService == null)
                return (false, []);

            try
            {
                var query = new QueryExpression("ribbondiffs")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("entity", "difftype", "rdx"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                };
                query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
                // Avoid sorting by picklist 'difftype' (0x80040250).
                query.AddOrder("entity", OrderType.Ascending);
                query.AddOrder("diffid", OrderType.Ascending);

                var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in RetrieveAll(orgService, query))
                {
                    var rawEntity = row.GetAttributeValue<string>("entity")?.Trim();
                    var entity = string.IsNullOrWhiteSpace(rawEntity)
                        ? RibbonXmlHelpers.ApplicationRibbonTarget
                        : rawEntity;

                    counts.TryAdd(entity, 0);

                    var diffType = row.GetAttributeValue<OptionSetValue>("difftype")?.Value ?? row.GetAttributeValue<int?>("difftype") ?? -1;
                    var rdx = row.GetAttributeValue<string>("rdx");
                    if (string.IsNullOrWhiteSpace(rdx))
                    {
                        if (diffType is 0 or 1)
                            counts[entity]++;
                        continue;
                    }

                    var el = TryParseElement(rdx);
                    if (el != null && string.Equals(el.Name.LocalName, "CustomAction", StringComparison.OrdinalIgnoreCase))
                        counts[entity]++;
                }

                var entities = counts
                    .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(kvp => (kvp.Key, kvp.Value))
                    .ToList();
                return (true, entities);
            }
            catch
            {
                return (false, []);
            }
        }

        internal static string? TryReadUnmanagedRibbonDiffXml(IOrganizationService? orgService, string entityName)
        {
            var (succeeded, xml) = TryReadUnmanagedRibbonLayer(orgService, entityName);
            return succeeded ? xml : null;
        }

        internal static (bool Succeeded, string? RibbonDiffXml) TryReadUnmanagedRibbonLayer(IOrganizationService? orgService, string entityName)
        {
            if (orgService == null || string.IsNullOrWhiteSpace(entityName))
                return (false, null);

            try
            {
                var isApplicationRibbon = RibbonXmlHelpers.IsApplicationRibbon(entityName);

                var diffsQuery = new QueryExpression("ribbondiffs")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("diffid", "difftype", "rdx", "sequence"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                };
                if (isApplicationRibbon)
                    diffsQuery.Criteria.AddCondition("entity", ConditionOperator.Null);
                else
                    diffsQuery.Criteria.AddCondition("entity", ConditionOperator.Equal, entityName);
                diffsQuery.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
                // Dataverse rejects sorting by picklist 'difftype' (0x80040250); sort by sequence, diffid instead.
                diffsQuery.AddOrder("sequence", OrderType.Ascending);
                diffsQuery.AddOrder("diffid", OrderType.Ascending);

                var commandsQuery = new QueryExpression("ribboncommands")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("command", "commanddefinition"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                };
                if (isApplicationRibbon)
                    commandsQuery.Criteria.AddCondition("entity", ConditionOperator.Null);
                else
                    commandsQuery.Criteria.AddCondition("entity", ConditionOperator.Equal, entityName);
                commandsQuery.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
                commandsQuery.AddOrder("command", OrderType.Ascending);

                var rulesQuery = new QueryExpression("ribbonrules")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("ruleid", "ruletype", "ruledefinition"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                };
                if (isApplicationRibbon)
                    rulesQuery.Criteria.AddCondition("entity", ConditionOperator.Null);
                else
                    rulesQuery.Criteria.AddCondition("entity", ConditionOperator.Equal, entityName);
                rulesQuery.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
                rulesQuery.AddOrder("ruleid", OrderType.Ascending);

                var diffs = RetrieveAll(orgService, diffsQuery);
                var commands = RetrieveAll(orgService, commandsQuery);
                var rules = RetrieveAll(orgService, rulesQuery);

                if (diffs.Count == 0 && commands.Count == 0 && rules.Count == 0)
                    return (true, EmptyRibbonDiffXml);

                var customActions = new XElement("CustomActions");
                var locLabels = new XElement("LocLabels");
                var commandDefinitions = new XElement("CommandDefinitions");
                var displayRules = new XElement("DisplayRules");
                var enableRules = new XElement("EnableRules");

                foreach (var row in diffs)
                {
                    var diffType = row.GetAttributeValue<OptionSetValue>("difftype")?.Value ?? row.GetAttributeValue<int?>("difftype") ?? -1;
                    var rdx = row.GetAttributeValue<string>("rdx");
                    if (string.IsNullOrWhiteSpace(rdx)) continue;

                    var el = TryParseElement(rdx);
                    if (el == null) continue;

                    if (diffType is 0 or 1 || string.Equals(el.Name.LocalName, "CustomAction", StringComparison.OrdinalIgnoreCase) || string.Equals(el.Name.LocalName, "HideCustomAction", StringComparison.OrdinalIgnoreCase))
                        customActions.Add(el);
                    else if (diffType == 3 || string.Equals(el.Name.LocalName, "LocLabel", StringComparison.OrdinalIgnoreCase))
                        locLabels.Add(el);
                }

                foreach (var row in commands)
                {
                    var defXml = row.GetAttributeValue<string>("commanddefinition");
                    if (string.IsNullOrWhiteSpace(defXml)) continue;
                    var el = TryParseElement(defXml);
                    if (el != null)
                        commandDefinitions.Add(el);
                }

                foreach (var row in rules)
                {
                    var ruleDef = row.GetAttributeValue<string>("ruledefinition");
                    if (string.IsNullOrWhiteSpace(ruleDef)) continue;
                    var el = TryParseElement(ruleDef);
                    if (el == null) continue;

                    var ruleType = row.GetAttributeValue<OptionSetValue>("ruletype")?.Value ?? row.GetAttributeValue<int?>("ruletype") ?? -1;
                    if (string.Equals(el.Name.LocalName, "DisplayRule", StringComparison.OrdinalIgnoreCase) || ruleType == 0)
                        displayRules.Add(el);
                    else
                        enableRules.Add(el);
                }

                var root = new XElement("RibbonDiffXml",
                    customActions,
                    new XElement("Templates", new XElement("RibbonTemplates", new XAttribute("Id", "Mscrm.Templates"))),
                    commandDefinitions,
                    new XElement("RuleDefinitions",
                        new XElement("TabDisplayRules"),
                        displayRules,
                        enableRules),
                    locLabels);

                return (true, root.ToString(SaveOptions.DisableFormatting));
            }
            catch
            {
                // Fall back to existing solution export / RetrieveEntityRibbon when tables are unavailable or unmocked.
                return (false, null);
            }
        }

        internal static Dictionary<string, string> ReadManagedLocLabels(IOrganizationService? orgService, string entityName)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (orgService == null || string.IsNullOrWhiteSpace(entityName) || string.Equals(entityName, EntityToken, StringComparison.Ordinal))
                return result;

            try
            {
                var query = new QueryExpression("ribbondiffs")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("rdx"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                };
                var isApplicationRibbon = RibbonXmlHelpers.IsApplicationRibbon(entityName);
                if (isApplicationRibbon)
                {
                    query.Criteria.AddCondition("entity", ConditionOperator.Null);
                }
                else
                {
                    var entityFilter = query.Criteria.AddFilter(LogicalOperator.Or);
                    entityFilter.AddCondition("entity", ConditionOperator.Equal, entityName);
                    entityFilter.AddCondition("entity", ConditionOperator.Null);
                }
                query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, true);
                query.Criteria.AddCondition("difftype", ConditionOperator.Equal, 3);
                query.AddOrder("solutionid", OrderType.Ascending);

                foreach (var row in RetrieveAll(orgService, query))
                {
                    var rdx = row.GetAttributeValue<string>("rdx");
                    if (string.IsNullOrWhiteSpace(rdx)) continue;

                    var el = TryParseElement(rdx);
                    if (el == null) continue;

                    var labels = string.Equals(el.Name.LocalName, "LocLabel", StringComparison.OrdinalIgnoreCase)
                        ? new[] { el }
                        : el.Descendants("LocLabel");

                    foreach (var loc in labels)
                    {
                        var id = (string?)loc.Attribute("Id");
                        if (string.IsNullOrWhiteSpace(id)) continue;

                        var desc = loc.Descendants("Title")
                            .Select(t => (string?)t.Attribute("description"))
                            .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));
                        if (string.IsNullOrWhiteSpace(desc)) continue;

                        result.TryAdd(id!, desc!);
                        if (!isApplicationRibbon && id!.Contains(EntityToken, StringComparison.Ordinal))
                            result.TryAdd(id.Replace(EntityToken, entityName, StringComparison.Ordinal), desc!);
                    }
                }
            }
            catch
            {
                // Best-effort enrichment only.
            }

            return result;
        }

        internal static Dictionary<string, string> ReadManagedProvenance(IOrganizationService? orgService, string entityName)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (orgService == null || string.IsNullOrWhiteSpace(entityName) || string.Equals(entityName, EntityToken, StringComparison.Ordinal))
                return result;

            try
            {
                var query = new QueryExpression("ribbondiffs")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("rdx", "solutionid"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                };
                var isApplicationRibbon = RibbonXmlHelpers.IsApplicationRibbon(entityName);
                if (isApplicationRibbon)
                {
                    query.Criteria.AddCondition("entity", ConditionOperator.Null);
                }
                else
                {
                    var entityFilter = query.Criteria.AddFilter(LogicalOperator.Or);
                    entityFilter.AddCondition("entity", ConditionOperator.Equal, entityName);
                    entityFilter.AddCondition("entity", ConditionOperator.Null);
                }
                query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, true);
                query.Criteria.AddCondition("difftype", ConditionOperator.LessEqual, 1);
                query.AddOrder("solutionid", OrderType.Ascending);

                var controlSolutions = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);
                var solutionIds = new HashSet<Guid>();

                foreach (var row in RetrieveAll(orgService, query))
                {
                    var solId = row.GetAttributeValue<Guid?>("solutionid")
                        ?? row.GetAttributeValue<EntityReference>("solutionid")?.Id
                        ?? Guid.Empty;
                    if (solId == Guid.Empty) continue;

                    var rdx = row.GetAttributeValue<string>("rdx");
                    if (string.IsNullOrWhiteSpace(rdx) || !rdx.Contains('<')) continue;

                    var el = TryParseElement(rdx);
                    if (el == null) continue;

                    var def = string.Equals(el.Name.LocalName, "CommandUIDefinition", StringComparison.OrdinalIgnoreCase)
                        ? el
                        : el.Descendants("CommandUIDefinition").FirstOrDefault();
                    if (def == null) continue;

                    foreach (var node in def.DescendantsAndSelf())
                    {
                        var id = (string?)node.Attribute("Id");
                        if (string.IsNullOrWhiteSpace(id)) continue;

                        AddControlSolution(controlSolutions, id!, solId);
                        if (!isApplicationRibbon && id!.Contains(EntityToken, StringComparison.Ordinal))
                            AddControlSolution(controlSolutions, id.Replace(EntityToken, entityName, StringComparison.Ordinal), solId);
                        solutionIds.Add(solId);
                    }
                }

                if (solutionIds.Count == 0)
                    return result;

                var solutionNames = ResolveSolutionNames(orgService, solutionIds);
                foreach (var (controlId, solList) in controlSolutions)
                {
                    var match = solList
                        .Select(id => solutionNames.TryGetValue(id, out var name) ? name : null)
                        .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name) && !string.Equals(name, SystemSolution, StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrWhiteSpace(match))
                        result[controlId] = match!;
                }
            }
            catch
            {
                // Best-effort enrichment only.
            }

            return result;
        }

        private static void AddControlSolution(Dictionary<string, List<Guid>> map, string controlId, Guid solutionId)
        {
            if (!map.TryGetValue(controlId, out var list))
            {
                list = [];
                map[controlId] = list;
            }
            if (!list.Contains(solutionId))
                list.Add(solutionId);
        }

        private static Dictionary<Guid, string> ResolveSolutionNames(IOrganizationService orgService, HashSet<Guid> solutionIds)
        {
            var map = new Dictionary<Guid, string>();
            var ids = solutionIds.ToArray();
            for (var i = 0; i < ids.Length; i += 40)
            {
                var chunk = ids.Skip(i).Take(40).Cast<object>().ToArray();
                var query = new QueryExpression("solution")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("solutionid", "uniquename")
                };
                query.Criteria.AddCondition("solutionid", ConditionOperator.In, chunk);
                foreach (var row in orgService.RetrieveMultiple(query)?.Entities ?? Enumerable.Empty<Entity>())
                {
                    var name = row.GetAttributeValue<string>("uniquename");
                    if (!string.IsNullOrWhiteSpace(name))
                        map[row.Id] = name!;
                }
            }
            return map;
        }

        private static List<Entity> RetrieveAll(IOrganizationService orgService, QueryExpression query)
        {
            var results = new List<Entity>();
            while (true)
            {
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                    results.AddRange(page.Entities);
                if (page == null || !page.MoreRecords)
                    return results;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }

        internal static XElement? TryReadOobCommandDefinition(IOrganizationService? orgService, string entityName, string commandId)
        {
            if (orgService == null || string.IsNullOrWhiteSpace(entityName) || string.IsNullOrWhiteSpace(commandId))
                return null;

            var isApplicationRibbon = RibbonXmlHelpers.IsApplicationRibbon(entityName);
            var trimmedCommandId = commandId.Trim();

            try
            {
                // For entity ribbons, check entity-specific ribboncommands first, then fall back to global (entity eq null)
                // since many OOB commands (e.g. Mscrm.RunReportReport, Mscrm.ReportMenu.Form/Grid) live on ApplicationRibbon.
                if (!isApplicationRibbon)
                {
                    var entityCmd = QueryOobCommandDefinition(orgService, entityName, trimmedCommandId);
                    if (entityCmd != null)
                        return entityCmd;
                }

                return QueryOobCommandDefinition(orgService, entityFilter: null, trimmedCommandId);
            }
            catch
            {
                return null;
            }
        }

        private static XElement? QueryOobCommandDefinition(IOrganizationService orgService, string? entityFilter, string commandId)
        {
            var query = new QueryExpression("ribboncommands")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("command", "commanddefinition", "ismanaged", "solutionid"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 50 }
            };
            query.Criteria.AddCondition("command", ConditionOperator.Equal, commandId);
            if (entityFilter == null)
                query.Criteria.AddCondition("entity", ConditionOperator.Null);
            else
                query.Criteria.AddCondition("entity", ConditionOperator.Equal, entityFilter);

            var rows = RetrieveAll(orgService, query);
            if (rows.Count == 0)
                return null;

            // Prefer managed base definition when available; otherwise take the first valid CommandDefinition.
            var ordered = rows
                .OrderByDescending(r => r.GetAttributeValue<bool?>("ismanaged") == true)
                .ToList();

            foreach (var row in ordered)
            {
                var defXml = row.GetAttributeValue<string>("commanddefinition");
                if (string.IsNullOrWhiteSpace(defXml))
                    continue;
                var el = TryParseElement(defXml);
                if (el != null && string.Equals(el.Name.LocalName, "CommandDefinition", StringComparison.OrdinalIgnoreCase))
                    return el;
            }
            return null;
        }

        internal static string? TryResolveButtonCommandId(IOrganizationService? orgService, string entityName, string buttonId)
        {
            if (orgService == null || string.IsNullOrWhiteSpace(entityName) || string.IsNullOrWhiteSpace(buttonId))
                return null;

            var trimmedButtonId = buttonId.Trim();
            try
            {
                byte[]? compressedXml;
                if (RibbonXmlHelpers.IsApplicationRibbon(entityName))
                {
                    var appResponse = orgService.Execute(new RetrieveApplicationRibbonRequest()) as RetrieveApplicationRibbonResponse;
                    compressedXml = appResponse?.CompressedApplicationRibbonXml;
                }
                else
                {
                    var filter = RibbonValidation.DetectRibbonFilter(trimmedButtonId);
                    var response = orgService.Execute(new RetrieveEntityRibbonRequest
                    {
                        EntityName = entityName,
                        RibbonLocationFilter = filter
                    }) as RetrieveEntityRibbonResponse;
                    compressedXml = response?.CompressedEntityXml;
                }

                if (compressedXml is { Length: > 0 })
                {
                    using var ms = new MemoryStream(compressedXml);
                    using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
                    var entry = zip.GetEntry("RibbonXml.xml") ??
                                zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
                    if (entry != null)
                    {
                        using var strm = entry.Open();
                        var doc = XDocument.Load(strm);
                        var ctrl = doc.Descendants()
                            .FirstOrDefault(e =>
                                e.Name.LocalName is "Button" or "FlyoutAnchor" or "SplitButton" &&
                                string.Equals((string?)e.Attribute("Id"), trimmedButtonId, StringComparison.OrdinalIgnoreCase));
                        var cmd = ((string?)ctrl?.Attribute("Command"))?.Trim();
                        if (!string.IsNullOrWhiteSpace(cmd))
                            return cmd;
                    }
                }
            }
            catch
            {
                // Best-effort lookup.
            }

            return null;
        }

        private static XElement? TryParseElement(string xml)
        {
            try
            {
                return XElement.Parse(xml);
            }
            catch
            {
                return null;
            }
        }
    }
}
