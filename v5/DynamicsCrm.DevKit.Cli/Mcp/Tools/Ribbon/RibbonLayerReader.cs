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

        internal sealed record SolutionRibbonExtract(
            string Entity,
            string RibbonDiffXml,
            int CustomActionCount,
            int HideActionCount,
            int CommandDefinitionCount,
            int RuleCount,
            int LocLabelCount,
            IReadOnlyList<string> ReferencedJsWebResources);

        internal static (bool Succeeded, List<(string Name, int ButtonCount)> Entities) TryListEntitiesWithUnmanagedRibbon(IOrganizationService? orgService) =>
            TryListEntitiesWithRibbonCore(orgService, solutionId: null, entityNameFilter: null, unmanagedOnly: true);

        internal static (bool Succeeded, List<(string Name, int ButtonCount)> Entities) TryListEntitiesWithRibbon(
            IOrganizationService? orgService,
            Guid? solutionId = null,
            string? entityNameFilter = null) =>
            TryListEntitiesWithRibbonCore(orgService, solutionId, entityNameFilter, unmanagedOnly: false);

        private static (bool Succeeded, List<(string Name, int ButtonCount)> Entities) TryListEntitiesWithRibbonCore(
            IOrganizationService? orgService,
            Guid? solutionId,
            string? entityNameFilter,
            bool unmanagedOnly)
        {
            if (orgService == null)
                return (false, []);

            var rows = new List<Entity>();
            var anyQuerySucceeded = false;
            var hasEntityFilter = !string.IsNullOrWhiteSpace(entityNameFilter);
            var isAppRibbonFilter = hasEntityFilter && RibbonXmlHelpers.IsApplicationRibbon(entityNameFilter!);

            foreach (var diffTable in new[] { "ribbondiff", "ribbondiffs" })
            {
                // Primary query on ribbondiff/ribbondiffs (avoid OrderBy on diffid/difftype which some Dataverse orgs reject)
                try
                {
                    var query = new QueryExpression(diffTable)
                    {
                        NoLock = true,
                        ColumnSet = new ColumnSet("entity", "difftype", "rdx", "solutionid"),
                        PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                    };
                    if (hasEntityFilter)
                    {
                        if (isAppRibbonFilter)
                            query.Criteria.AddCondition("entity", ConditionOperator.Null);
                        else
                            query.Criteria.AddCondition("entity", ConditionOperator.Equal, entityNameFilter!.Trim().ToLowerInvariant());
                    }
                    if (solutionId.HasValue && solutionId.Value != Guid.Empty)
                        query.Criteria.AddCondition("solutionid", ConditionOperator.Equal, solutionId.Value);
                    else if (unmanagedOnly)
                        query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);

                    rows.AddRange(RetrieveAll(orgService, query));
                    anyQuerySucceeded = true;
                }
                catch
                {
                    // Fall through to per-entity query or alternate logical name below.
                }

                // Fallback when filtering by solutionid threw or returned 0: query by entity directly and filter solutionid in memory
                if (rows.Count == 0 && (hasEntityFilter || (solutionId.HasValue && solutionId.Value != Guid.Empty)))
                {
                    var candidateEntities = hasEntityFilter
                        ? new List<string> { isAppRibbonFilter ? RibbonXmlHelpers.ApplicationRibbonTarget : entityNameFilter!.Trim().ToLowerInvariant() }
                        : ResolveSolutionEntityLogicalNames(orgService, solutionId!.Value);

                    foreach (var entity in candidateEntities)
                    {
                        try
                        {
                            var perEntity = new QueryExpression(diffTable)
                            {
                                NoLock = true,
                                ColumnSet = new ColumnSet("entity", "difftype", "rdx", "solutionid"),
                                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                            };
                            if (RibbonXmlHelpers.IsApplicationRibbon(entity))
                                perEntity.Criteria.AddCondition("entity", ConditionOperator.Null);
                            else
                                perEntity.Criteria.AddCondition("entity", ConditionOperator.Equal, entity);

                            var fetched = RetrieveAll(orgService, perEntity);
                            anyQuerySucceeded = true;
                            foreach (var r in fetched)
                            {
                                if (MatchesSolutionOrUnscoped(r, solutionId, isAppRibbon: RibbonXmlHelpers.IsApplicationRibbon(entity)))
                                    rows.Add(r);
                            }
                        }
                        catch
                        {
                            // Skip entity if unreadable.
                        }
                    }
                }

                if (rows.Count > 0)
                    break;
            }

            if (!anyQuerySucceeded)
                return (false, []);

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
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

        /// <summary>
        /// Extracts all Classic Ribbon (<c>RibbonDiffXml</c>) customizations belonging to <paramref name="solutionId"/>
        /// across both custom tables (<c>isFullEntity=true</c>), system tables, and global <c>applicationribbon</c>.
        /// Queries <c>ribbondiffs</c>, <c>ribboncommands</c>, and <c>ribbonrules</c> directly (including managed layers),
        /// never relying solely on <c>solutioncomponent</c> type 50/55 rows.
        /// </summary>
        internal static List<SolutionRibbonExtract> ExtractSolutionRibbons(
            IOrganizationService orgService,
            Guid solutionId,
            IReadOnlyCollection<string> candidateEntities,
            bool includeApplicationRibbon = true)
        {
            if (orgService == null)
                return [];

            var diffs = QueryRibbonTableBySolutionOrEntities(
                orgService, ["ribbondiff", "ribbondiffs"], new ColumnSet("entity", "diffid", "difftype", "rdx", "sequence"),
                solutionId, candidateEntities, includeApplicationRibbon);
            var commands = QueryRibbonTableBySolutionOrEntities(
                orgService, ["ribboncommand", "ribboncommands"], new ColumnSet("entity", "command", "commanddefinition"),
                solutionId, candidateEntities, includeApplicationRibbon);
            var rules = QueryRibbonTableBySolutionOrEntities(
                orgService, ["ribbonrule", "ribbonrules"], new ColumnSet("entity", "ruleid", "ruletype", "ruledefinition"),
                solutionId, candidateEntities, includeApplicationRibbon);

            var entityNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in diffs.Concat(commands).Concat(rules))
                entityNames.Add(NormalizeRibbonEntity(row.GetAttributeValue<string>("entity")));

            var extracts = new List<SolutionRibbonExtract>();
            foreach (var entity in entityNames.OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
            {
                var eDiffs = diffs.Where(r => string.Equals(NormalizeRibbonEntity(r.GetAttributeValue<string>("entity")), entity, StringComparison.OrdinalIgnoreCase)).ToList();
                var eCommands = commands.Where(r => string.Equals(NormalizeRibbonEntity(r.GetAttributeValue<string>("entity")), entity, StringComparison.OrdinalIgnoreCase)).ToList();
                var eRules = rules.Where(r => string.Equals(NormalizeRibbonEntity(r.GetAttributeValue<string>("entity")), entity, StringComparison.OrdinalIgnoreCase)).ToList();

                var customActions = new XElement("CustomActions");
                var locLabels = new XElement("LocLabels");
                var commandDefinitions = new XElement("CommandDefinitions");
                var tabDisplayRules = new XElement("TabDisplayRules");
                var displayRules = new XElement("DisplayRules");
                var enableRules = new XElement("EnableRules");

                var customActionCount = 0;
                var hideActionCount = 0;

                foreach (var row in eDiffs)
                {
                    var diffType = row.GetAttributeValue<OptionSetValue>("difftype")?.Value ?? row.GetAttributeValue<int?>("difftype") ?? -1;
                    var rdx = row.GetAttributeValue<string>("rdx");
                    if (string.IsNullOrWhiteSpace(rdx)) continue;
                    var el = TryParseElement(rdx);
                    if (el == null) continue;

                    if (string.Equals(el.Name.LocalName, "HideCustomAction", StringComparison.OrdinalIgnoreCase))
                    {
                        customActions.Add(el);
                        hideActionCount++;
                    }
                    else if (diffType is 0 or 1 || string.Equals(el.Name.LocalName, "CustomAction", StringComparison.OrdinalIgnoreCase))
                    {
                        customActions.Add(el);
                        customActionCount++;
                    }
                    else if (diffType == 3 || string.Equals(el.Name.LocalName, "LocLabel", StringComparison.OrdinalIgnoreCase))
                    {
                        locLabels.Add(el);
                    }
                }

                foreach (var row in eCommands)
                {
                    var defXml = row.GetAttributeValue<string>("commanddefinition");
                    if (string.IsNullOrWhiteSpace(defXml)) continue;
                    var el = TryParseElement(defXml);
                    if (el != null)
                        commandDefinitions.Add(el);
                }

                foreach (var row in eRules)
                {
                    var ruleDef = row.GetAttributeValue<string>("ruledefinition");
                    if (string.IsNullOrWhiteSpace(ruleDef)) continue;
                    var el = TryParseElement(ruleDef);
                    if (el == null) continue;
                    var ruleType = row.GetAttributeValue<OptionSetValue>("ruletype")?.Value ?? row.GetAttributeValue<int?>("ruletype") ?? -1;
                    AddRuleToBucket(el, ruleType, tabDisplayRules, displayRules, enableRules);
                }

                var cmdCount = commandDefinitions.Elements().Count();
                var ruleCount = tabDisplayRules.Elements().Count() + displayRules.Elements().Count() + enableRules.Elements().Count();
                var labelCount = locLabels.Elements().Count();

                // Only emit entities that have actual custom RibbonDiffXml content
                if (customActionCount == 0 && hideActionCount == 0 && cmdCount == 0 && ruleCount == 0 && labelCount == 0)
                    continue;

                var root = new XElement("RibbonDiffXml",
                    customActions,
                    new XElement("Templates", new XElement("RibbonTemplates", new XAttribute("Id", "Mscrm.Templates"))),
                    commandDefinitions,
                    new XElement("RuleDefinitions", tabDisplayRules, displayRules, enableRules),
                    locLabels);

                var jsLibs = root.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "JavaScriptFunction", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(e.Name.LocalName, "CustomRule", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Attribute("Library")?.Value?.Trim())
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Select(v => v!.StartsWith("$webresource:", StringComparison.OrdinalIgnoreCase) ? v["$webresource:".Length..] : v)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(v => v, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                extracts.Add(new SolutionRibbonExtract(
                    Entity: entity,
                    RibbonDiffXml: root.ToString(SaveOptions.None),
                    CustomActionCount: customActionCount,
                    HideActionCount: hideActionCount,
                    CommandDefinitionCount: cmdCount,
                    RuleCount: ruleCount,
                    LocLabelCount: labelCount,
                    ReferencedJsWebResources: jsLibs));
            }

            return extracts;
        }

        private static string NormalizeRibbonEntity(string? rawEntity) =>
            string.IsNullOrWhiteSpace(rawEntity) ? RibbonXmlHelpers.ApplicationRibbonTarget : rawEntity.Trim().ToLowerInvariant();

        private static List<Entity> QueryRibbonTableBySolutionOrEntities(
            IOrganizationService orgService,
            string[] tableNames,
            ColumnSet columns,
            Guid solutionId,
            IReadOnlyCollection<string> candidateEntities,
            bool includeApplicationRibbon)
        {
            var results = new List<Entity>();
            var seen = new HashSet<Guid>();
            var colsWithSol = new ColumnSet(columns.Columns.ToArray());
            if (!colsWithSol.Columns.Contains("solutionid"))
                colsWithSol.AddColumn("solutionid");

            foreach (var tableName in tableNames)
            {
                // 1. Try direct solutionid query (no ismanaged filter — works for both Managed and Unmanaged solutions)
                if (solutionId != Guid.Empty)
                {
                    try
                    {
                        var bySol = new QueryExpression(tableName)
                        {
                            NoLock = true,
                            ColumnSet = colsWithSol,
                            PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                        };
                        bySol.Criteria.AddCondition("solutionid", ConditionOperator.Equal, solutionId);
                        foreach (var row in RetrieveAll(orgService, bySol))
                        {
                            if (row.Id == Guid.Empty || seen.Add(row.Id))
                                results.Add(row);
                        }
                    }
                    catch
                    {
                        // Some Dataverse orgs reject solutionid filter or table name; fall through to per-entity queries.
                    }
                }

                // 2. Query per-entity (works even if solutionid-only query threw or returned 0)
                if (results.Count == 0)
                {
                    var targets = new List<string>(candidateEntities.Where(e => !string.IsNullOrWhiteSpace(e)).Distinct(StringComparer.OrdinalIgnoreCase));
                    if (includeApplicationRibbon)
                        targets.Add(RibbonXmlHelpers.ApplicationRibbonTarget);

                    foreach (var entity in targets)
                    {
                        var isAppRibbon = RibbonXmlHelpers.IsApplicationRibbon(entity);
                        try
                        {
                            var perEntity = new QueryExpression(tableName)
                            {
                                NoLock = true,
                                ColumnSet = colsWithSol,
                                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                            };
                            if (isAppRibbon)
                                perEntity.Criteria.AddCondition("entity", ConditionOperator.Null);
                            else
                                perEntity.Criteria.AddCondition("entity", ConditionOperator.Equal, entity.Trim().ToLowerInvariant());

                            if (solutionId != Guid.Empty && isAppRibbon)
                                perEntity.Criteria.AddCondition("solutionid", ConditionOperator.Equal, solutionId);

                            foreach (var row in RetrieveAll(orgService, perEntity))
                            {
                                if (!MatchesSolutionOrUnscoped(row, solutionId == Guid.Empty ? null : solutionId, isAppRibbon))
                                    continue;
                                if (row.Id == Guid.Empty || seen.Add(row.Id))
                                    results.Add(row);
                            }
                        }
                        catch
                        {
                            // Skip unreadable entity/table gracefully.
                        }
                    }
                }

                if (results.Count > 0)
                    break;
            }

            return results;
        }

        private static bool MatchesSolutionOrUnscoped(Entity row, Guid? solutionId, bool isAppRibbon)
        {
            if (!solutionId.HasValue || solutionId.Value == Guid.Empty)
                return true;

            Guid rowSolId = Guid.Empty;
            if (row.Attributes.TryGetValue("solutionid", out var raw) && raw != null)
            {
                rowSolId = raw is Guid g ? g : raw is EntityReference er ? er.Id : Guid.Empty;
            }

            if (rowSolId != Guid.Empty)
                return rowSolId == solutionId.Value;

            // For applicationribbon, never include unscoped rows (avoids pulling OOB System ribbon).
            // For explicit entity queries (or mocks without solutionid), allow when solutionid wasn't populated.
            return !isAppRibbon;
        }

        private static List<string> ResolveSolutionEntityLogicalNames(IOrganizationService orgService, Guid solutionId)
        {
            var names = new List<string>();
            if (solutionId == Guid.Empty) return names;
            try
            {
                var scQuery = new QueryExpression("solutioncomponent")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("objectid"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                    Criteria = new FilterExpression
                    {
                        Conditions =
                        {
                            new ConditionExpression("solutionid", ConditionOperator.Equal, solutionId),
                            new ConditionExpression("componenttype", ConditionOperator.Equal, 1)
                        }
                    }
                };
                foreach (var row in RetrieveAll(orgService, scQuery))
                {
                    var metaId = row.GetAttributeValue<Guid>("objectid");
                    if (metaId == Guid.Empty) continue;
                    try
                    {
                        var resp = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)orgService.Execute(
                            new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
                            {
                                MetadataId = metaId,
                                EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity
                            });
                        var logical = resp?.EntityMetadata?.LogicalName;
                        if (!string.IsNullOrWhiteSpace(logical))
                            names.Add(logical);
                    }
                    catch { }
                }
            }
            catch { }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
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

                var (diffsOk, diffs) = TryQueryUnmanagedRibbonTable(
                    orgService,
                    ["ribbondiff", "ribbondiffs"],
                    new ColumnSet("diffid", "difftype", "rdx", "sequence"),
                    entityName,
                    isApplicationRibbon);

                var (commandsOk, commands) = TryQueryUnmanagedRibbonTable(
                    orgService,
                    ["ribboncommand", "ribboncommands"],
                    new ColumnSet("command", "commanddefinition"),
                    entityName,
                    isApplicationRibbon);

                var (rulesOk, rules) = TryQueryUnmanagedRibbonTable(
                    orgService,
                    ["ribbonrule", "ribbonrules"],
                    new ColumnSet("ruleid", "ruletype", "ruledefinition"),
                    entityName,
                    isApplicationRibbon);

                if (!diffsOk || !commandsOk || !rulesOk)
                    return (false, null);

                if (diffs.Count == 0 && commands.Count == 0 && rules.Count == 0)
                    return (true, EmptyRibbonDiffXml);

                diffs.Sort((a, b) =>
                {
                    var seqCmp = (a.GetAttributeValue<int?>("sequence") ?? 0).CompareTo(b.GetAttributeValue<int?>("sequence") ?? 0);
                    if (seqCmp != 0) return seqCmp;
                    return string.Compare(a.GetAttributeValue<string>("diffid"), b.GetAttributeValue<string>("diffid"), StringComparison.OrdinalIgnoreCase);
                });
                commands.Sort((a, b) =>
                    string.Compare(a.GetAttributeValue<string>("command"), b.GetAttributeValue<string>("command"), StringComparison.OrdinalIgnoreCase));
                rules.Sort((a, b) =>
                    string.Compare(a.GetAttributeValue<string>("ruleid"), b.GetAttributeValue<string>("ruleid"), StringComparison.OrdinalIgnoreCase));

                var customActions = new XElement("CustomActions");
                var locLabels = new XElement("LocLabels");
                var commandDefinitions = new XElement("CommandDefinitions");
                var tabDisplayRules = new XElement("TabDisplayRules");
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
                    AddRuleToBucket(el, ruleType, tabDisplayRules, displayRules, enableRules);
                }

                var root = new XElement("RibbonDiffXml",
                    customActions,
                    new XElement("Templates", new XElement("RibbonTemplates", new XAttribute("Id", "Mscrm.Templates"))),
                    commandDefinitions,
                    new XElement("RuleDefinitions",
                        tabDisplayRules,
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

        private static void AddRuleToBucket(
            XElement el,
            int ruleType,
            XElement tabDisplayRules,
            XElement displayRules,
            XElement enableRules)
        {
            // Element name is authoritative: Dataverse ribbonrule stores ruletype=2 for DisplayRule,
            // ruletype=1 for EnableRule, and ruletype=3 for TabDisplayRule, so checking ruletype==2 before
            // the element name previously routed <DisplayRule> into <TabDisplayRules>.
            if (string.Equals(el.Name.LocalName, "TabDisplayRule", StringComparison.OrdinalIgnoreCase))
                tabDisplayRules.Add(el);
            else if (string.Equals(el.Name.LocalName, "DisplayRule", StringComparison.OrdinalIgnoreCase))
                displayRules.Add(el);
            else if (string.Equals(el.Name.LocalName, "EnableRule", StringComparison.OrdinalIgnoreCase))
                enableRules.Add(el);
            else if (ruleType == 3)
                tabDisplayRules.Add(el);
            else if (ruleType == 2 || ruleType == 0)
                displayRules.Add(el);
            else
                enableRules.Add(el);
        }

        private static (bool Succeeded, List<Entity> Rows) TryQueryUnmanagedRibbonTable(
            IOrganizationService orgService,
            string[] tableNames,
            ColumnSet columns,
            string entityName,
            bool isApplicationRibbon)
        {
            var anySucceeded = false;
            foreach (var tableName in tableNames)
            {
                try
                {
                    var query = new QueryExpression(tableName)
                    {
                        NoLock = true,
                        ColumnSet = columns,
                        PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                    };
                    if (isApplicationRibbon)
                        query.Criteria.AddCondition("entity", ConditionOperator.Null);
                    else
                        query.Criteria.AddCondition("entity", ConditionOperator.Equal, entityName);
                    query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);

                    var fetched = RetrieveAll(orgService, query);
                    anySucceeded = true;
                    if (fetched.Count > 0)
                        return (true, fetched);

                    if (isApplicationRibbon)
                    {
                        var emptyEntityQuery = new QueryExpression(tableName)
                        {
                            NoLock = true,
                            ColumnSet = columns,
                            PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                        };
                        emptyEntityQuery.Criteria.AddCondition("entity", ConditionOperator.Equal, string.Empty);
                        emptyEntityQuery.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);

                        var emptyEntityFetched = RetrieveAll(orgService, emptyEntityQuery);
                        if (emptyEntityFetched.Count > 0)
                            return (true, emptyEntityFetched);
                    }
                }
                catch
                {
                    // Try alternate logical name (singular vs plural).
                }
            }

            return (anySucceeded, []);
        }

        internal static string? SelectPreferredTitle(XElement locLabelEl, int preferredLcid = 1033)
        {
            var titles = locLabelEl.Descendants("Title")
                .Select(t => (
                    Desc: ((string?)t.Attribute("description"))?.Trim(),
                    Lcid: int.TryParse((string?)t.Attribute("languagecode"), out var lcid) ? lcid : (int?)null))
                .Where(t => !string.IsNullOrWhiteSpace(t.Desc))
                .ToList();

            if (titles.Count == 0)
                return null;

            if (preferredLcid > 0)
            {
                var exact = titles.FirstOrDefault(t => t.Lcid == preferredLcid);
                if (!string.IsNullOrWhiteSpace(exact.Desc))
                    return exact.Desc;
            }

            if (preferredLcid != 1033)
            {
                var enUs = titles.FirstOrDefault(t => t.Lcid == 1033);
                if (!string.IsNullOrWhiteSpace(enUs.Desc))
                    return enUs.Desc;
            }

            return titles[0].Desc;
        }

        internal static Dictionary<string, string> ExtractLocLabelsFromDocument(
            XDocument? doc,
            string? entityName = null,
            int preferredLcid = 1033)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (doc == null)
                return result;

            var isAppRibbon = string.IsNullOrWhiteSpace(entityName) || RibbonXmlHelpers.IsApplicationRibbon(entityName);
            foreach (var loc in doc.Descendants("LocLabel"))
            {
                var id = ((string?)loc.Attribute("Id"))?.Trim();
                if (string.IsNullOrWhiteSpace(id))
                    continue;

                var desc = SelectPreferredTitle(loc, preferredLcid);
                if (string.IsNullOrWhiteSpace(desc))
                    continue;

                result[id!] = desc!;
                if (!isAppRibbon && id!.Contains(EntityToken, StringComparison.Ordinal))
                    result.TryAdd(id.Replace(EntityToken, entityName!, StringComparison.Ordinal), desc!);
            }

            return result;
        }

        internal static Dictionary<string, string> ReadUnmanagedLocLabels(
            IOrganizationService? orgService,
            string entityName,
            int preferredLcid = 1033) =>
            ReadLocLabelsByManagedFlag(orgService, entityName, isManaged: false, preferredLcid);

        internal static Dictionary<string, string> ReadManagedLocLabels(
            IOrganizationService? orgService,
            string entityName,
            int preferredLcid = 1033) =>
            ReadLocLabelsByManagedFlag(orgService, entityName, isManaged: true, preferredLcid);

        private static Dictionary<string, string> ReadLocLabelsByManagedFlag(
            IOrganizationService? orgService,
            string entityName,
            bool isManaged,
            int preferredLcid)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (orgService == null || string.IsNullOrWhiteSpace(entityName) || string.Equals(entityName, EntityToken, StringComparison.Ordinal))
                return result;

            var isApplicationRibbon = RibbonXmlHelpers.IsApplicationRibbon(entityName);
            foreach (var tableName in new[] { "ribbondiff", "ribbondiffs" })
            {
                try
                {
                    var query = new QueryExpression(tableName)
                    {
                        NoLock = true,
                        ColumnSet = new ColumnSet("rdx"),
                        PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                    };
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
                    query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, isManaged);
                    query.Criteria.AddCondition("difftype", ConditionOperator.Equal, 3);
                    query.AddOrder("solutionid", OrderType.Ascending);

                    var rows = RetrieveAll(orgService, query);
                    foreach (var row in rows)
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
                            var id = ((string?)loc.Attribute("Id"))?.Trim();
                            if (string.IsNullOrWhiteSpace(id)) continue;

                            var desc = SelectPreferredTitle(loc, preferredLcid);
                            if (string.IsNullOrWhiteSpace(desc)) continue;

                            result.TryAdd(id!, desc!);
                            if (!isApplicationRibbon && id!.Contains(EntityToken, StringComparison.Ordinal))
                                result.TryAdd(id.Replace(EntityToken, entityName, StringComparison.Ordinal), desc!);
                        }
                    }

                    if (rows.Count > 0)
                        break;
                }
                catch
                {
                    // Try alternate logical name / best-effort enrichment only.
                }
            }

            return result;
        }

        internal static Dictionary<string, string> ReadManagedProvenance(IOrganizationService? orgService, string entityName)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (orgService == null || string.IsNullOrWhiteSpace(entityName) || string.Equals(entityName, EntityToken, StringComparison.Ordinal))
                return result;

            var isApplicationRibbon = RibbonXmlHelpers.IsApplicationRibbon(entityName);
            foreach (var tableName in new[] { "ribbondiff", "ribbondiffs" })
            {
                try
                {
                    var query = new QueryExpression(tableName)
                    {
                        NoLock = true,
                        ColumnSet = new ColumnSet("rdx", "solutionid"),
                        PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                    };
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

                    var rows = RetrieveAll(orgService, query);
                    if (rows.Count == 0)
                        continue;

                    var controlSolutions = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);
                    var solutionIds = new HashSet<Guid>();

                    foreach (var row in rows)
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

                    return result;
                }
                catch
                {
                    // Try alternate logical name / best-effort enrichment only.
                }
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

        internal static XElement? TryReadOobCommandDefinition(IOrganizationService? orgService, string entityName, string commandId) =>
            TryReadOobCommandDefinition(orgService, entityName, commandId, out _);

        internal static XElement? TryReadOobCommandDefinition(
            IOrganizationService? orgService,
            string entityName,
            string commandId,
            out string? diagnosticError)
        {
            diagnosticError = null;
            if (orgService == null || string.IsNullOrWhiteSpace(entityName) || string.IsNullOrWhiteSpace(commandId))
                return null;

            var isApplicationRibbon = RibbonXmlHelpers.IsApplicationRibbon(entityName);
            var normalizedEntity = entityName.Trim().ToLowerInvariant();
            var trimmedCommandId = commandId.Trim();
            string? lastError = null;

            // For entity ribbons, check entity-specific ribboncommands first, then fall back to global (entity eq null / '')
            // since many OOB commands (e.g. Mscrm.RunReportReport, Mscrm.ReportMenu.Form/Grid) live on either entity or ApplicationRibbon.
            if (!isApplicationRibbon)
            {
                var entityCmd = QueryOobCommandDefinition(orgService, normalizedEntity, trimmedCommandId, ref lastError);
                if (entityCmd != null)
                    return entityCmd;
            }

            var globalNullCmd = QueryOobCommandDefinition(orgService, entityFilter: null, trimmedCommandId, ref lastError);
            if (globalNullCmd != null)
                return globalNullCmd;

            var globalEmptyCmd = QueryOobCommandDefinition(orgService, entityFilter: string.Empty, trimmedCommandId, ref lastError);
            if (globalEmptyCmd != null)
                return globalEmptyCmd;

            diagnosticError = lastError;
            return null;
        }

        private static XElement? QueryOobCommandDefinition(
            IOrganizationService orgService,
            string? entityFilter,
            string commandId,
            ref string? lastError)
        {
            List<Entity>? rows = null;
            foreach (var logicalName in new[] { "ribboncommands", "ribboncommand" })
            {
                // First try with ismanaged so we can prefer the managed System base definition;
                // if Dataverse rejects extra columns or paging options, retry with the minimal ColumnSet.
                if (TryRetrieveRibbonCommandRows(orgService, logicalName, entityFilter, commandId, includeIsManaged: true, out rows, out var err))
                    break;

                lastError = err;
                if (TryRetrieveRibbonCommandRows(orgService, logicalName, entityFilter, commandId, includeIsManaged: false, out rows, out var minimalErr))
                    break;

                lastError = minimalErr;
            }

            if (rows == null || rows.Count == 0)
                return null;

            // Prefer managed base definition when available; otherwise take the first valid CommandDefinition.
            var ordered = rows
                .OrderByDescending(r => r.GetAttributeValue<bool?>("ismanaged") == true)
                .ToList();

            foreach (var row in ordered)
            {
                var defXml = row.GetAttributeValue<string>("commanddefinition");
                var cmdEl = TryParseCommandDefinition(defXml, commandId);
                if (cmdEl != null)
                    return cmdEl;
            }
            return null;
        }

        private static bool TryRetrieveRibbonCommandRows(
            IOrganizationService orgService,
            string logicalName,
            string? entityFilter,
            string commandId,
            bool includeIsManaged,
            out List<Entity> rows,
            out string? error)
        {
            try
            {
                var query = new QueryExpression(logicalName)
                {
                    NoLock = includeIsManaged,
                    ColumnSet = includeIsManaged
                        ? new ColumnSet("command", "commanddefinition", "ismanaged")
                        : new ColumnSet("command", "commanddefinition")
                };
                if (includeIsManaged)
                    query.PageInfo = new PagingInfo { PageNumber = 1, Count = 50 };

                query.Criteria.AddCondition("command", ConditionOperator.Equal, commandId);
                if (entityFilter == null)
                    query.Criteria.AddCondition("entity", ConditionOperator.Null);
                else
                    query.Criteria.AddCondition("entity", ConditionOperator.Equal, entityFilter);

                rows = includeIsManaged
                    ? RetrieveAll(orgService, query)
                    : (orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? []);
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                rows = [];
                error = $"{logicalName}: {ex.Message}";
                return false;
            }
        }

        private static XElement? TryParseCommandDefinition(string? defXml, string commandId)
        {
            if (string.IsNullOrWhiteSpace(defXml))
                return null;

            var el = TryParseElement(defXml!);
            if (el == null)
                return null;

            if (string.Equals(el.Name.LocalName, "CommandDefinition", StringComparison.OrdinalIgnoreCase))
                return el;

            var descendants = el.Descendants()
                .Where(d => string.Equals(d.Name.LocalName, "CommandDefinition", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (descendants.Count == 0)
                return null;

            return descendants.FirstOrDefault(d =>
                string.Equals((string?)d.Attribute("Id"), commandId, StringComparison.OrdinalIgnoreCase))
                ?? descendants[0];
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
            if (string.IsNullOrWhiteSpace(xml))
                return null;

            var trimmed = xml.Trim().TrimStart('\uFEFF');
            try
            {
                return XDocument.Parse(trimmed).Root;
            }
            catch
            {
                try
                {
                    return XElement.Parse(trimmed);
                }
                catch
                {
                    return null;
                }
            }
        }
    }
}
