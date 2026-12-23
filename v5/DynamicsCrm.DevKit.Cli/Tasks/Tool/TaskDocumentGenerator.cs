using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.Tasks.Tool
{
    internal class TaskDocumentGenerator
    {
        private const string NEW_LINE = "\r\n";
        private const string TAB = "\t";

        private static readonly HashSet<string> BlackList = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "asyncoperation", "bulkdeletefailure", "mailboxtrackingfolder", "principalobjectattributeaccess", "processsession", "syncerror", "userentityinstancedata", "duplicaterecord",
            "sharepointdocumentlocation", "sharepointdocument", "chat", "fax", "letter", "recurringappointmentmaster", "socialactivity", "activitypointer", "annotation", "slakpiinstance", "socialprofile", "postrole", "postregarding", "postfollow",
            "customeraddress", "customerrelationship", "activityparty", "actioncard", "connection", "fileattachment", "owner", "createdby", "createdonbehalfby", "modifiedby", "modifiedonbehalfby"
        };

        private static bool ShouldIncludeErdLookup(
            EntityMetadata metadata,
            LookupAttributeMetadata lookup,
            HashSet<string> solutionEntitySet,
            bool subcomponentsOnly = false,
            HashSet<Guid> solutionAttributeIds = null)
        {
            if (DocumentMetadataExtensions.ignoreAttributes.Contains(lookup.LogicalName)) return false;
            if (DocumentMetadataExtensions.ignoreAttributes2.Contains(lookup.LogicalName)) return false;
            if (subcomponentsOnly)
                return lookup.MetadataId.HasValue && solutionAttributeIds != null && solutionAttributeIds.Contains(lookup.MetadataId.Value);
            if (solutionEntitySet == null || (metadata.IsCustomEntity ?? false))
                return true;
            if (lookup.IsCustomAttribute ?? false)
                return true;
            // For System entities in solution ERD, keep OOB lookups only when they point to another entity in the solution (skip OOB self-loops & external noise)
            return metadata.ManyToOneRelationships != null && metadata.ManyToOneRelationships.Any(r =>
                string.Equals(r.ReferencingAttribute, lookup.LogicalName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(r.ReferencedEntity, metadata.LogicalName, StringComparison.OrdinalIgnoreCase) &&
                !BlackList.Contains(r.ReferencedEntity) &&
                solutionEntitySet.Contains(r.ReferencedEntity));
        }

        private static void AppendErdClassDef(
            StringBuilder sb,
            EntityMetadata metadata,
            HashSet<string> solutionEntitySet = null,
            bool subcomponentsOnly = false,
            HashSet<Guid> solutionAttributeIds = null)
        {
            sb.Append($"{TAB}class {metadata.SchemaName} {{{NEW_LINE}");
            sb.Append($"{TAB}{TAB}<<{metadata.GetEntitySummaryType()} · {metadata.GetShortOwnershipName()}>>{NEW_LINE}");
            sb.Append($"{TAB}{TAB}+Guid: {metadata.PrimaryIdAttribute}{NEW_LINE}");
            sb.Append($"{TAB}{TAB}+string: {metadata.PrimaryNameAttribute}{NEW_LINE}");
            foreach (var lookup in metadata.Attributes
                .OfType<LookupAttributeMetadata>()
                .OrderBy(x => x.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.SchemaName, StringComparer.OrdinalIgnoreCase))
            {
                if (!ShouldIncludeErdLookup(metadata, lookup, solutionEntitySet, subcomponentsOnly, solutionAttributeIds)) continue;
                sb.Append($"{TAB}{TAB}+Lookup: {lookup.LogicalName}{NEW_LINE}");
            }
            sb.Append($"{TAB}}}{NEW_LINE}");
        }

        private static HashSet<string> CollectLookupSchemaNames(
            EntityMetadata metadata,
            HashSet<string> solutionEntitySet = null,
            bool subcomponentsOnly = false,
            HashSet<Guid> solutionAttributeIds = null)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var lookup in metadata.Attributes
                .OfType<LookupAttributeMetadata>()
                .OrderBy(x => x.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.SchemaName, StringComparer.OrdinalIgnoreCase))
            {
                if (!ShouldIncludeErdLookup(metadata, lookup, solutionEntitySet, subcomponentsOnly, solutionAttributeIds)) continue;
                foreach (var rel in metadata.ManyToOneRelationships
                    .Where(x => x.ReferencingAttribute == lookup.LogicalName)
                    .OrderBy(x => x.ReferencingAttribute, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => x.ReferencedEntity, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => x.SchemaName, StringComparer.OrdinalIgnoreCase))
                {
                    set.Add(rel.SchemaName);
                }
            }
            return set;
        }

        private static void AppendErdEdges(StringBuilder sb, EntityMetadata metadata, string referencingSchemaName,
            Dictionary<string, EntityMetadata> metadataDict, HashSet<string> lookupSchemaNames, HashSet<string> solutionEntitySet = null)
        {
            var attrsByTarget = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var relationship in metadata.ManyToOneRelationships)
            {
                if (BlackList.Contains(relationship.ReferencingEntity) || BlackList.Contains(relationship.ReferencedEntity)) continue;
                if (!lookupSchemaNames.Contains(relationship.SchemaName)) continue;
                if (solutionEntitySet != null && !solutionEntitySet.Contains(relationship.ReferencedEntity)) continue;

                EntityMetadata referenced;
                if (metadataDict.TryGetValue(relationship.ReferencedEntity.ToLower(), out referenced))
                {
                    if (!attrsByTarget.TryGetValue(referenced.SchemaName, out var list))
                    {
                        list = new List<string>();
                        attrsByTarget[referenced.SchemaName] = list;
                    }
                    if (!string.IsNullOrWhiteSpace(relationship.ReferencingAttribute) &&
                        !list.Contains(relationship.ReferencingAttribute, StringComparer.OrdinalIgnoreCase))
                    {
                        list.Add(relationship.ReferencingAttribute);
                    }
                }
            }
            foreach (var kvp in attrsByTarget.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                var label = string.Join(", ", kvp.Value.OrderBy(a => a, StringComparer.OrdinalIgnoreCase));
                sb.Append($"{TAB}{referencingSchemaName} \"N\" --> \"1\" {kvp.Key} : {label}{NEW_LINE}");
            }
        }

        private List<EnumAttributeMetadata> GlobalOptionSet = new List<EnumAttributeMetadata>();
        private HashSet<string> GlobalOptionSetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, List<string>> GlobalOptionSetUsage = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> SolutionOptionSets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<string> entities = new List<string>();
        private HashSet<string> entitiesIncludeAll = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private SolutionSubcomponentScope subcomponentScope = new SolutionSubcomponentScope();
        private Dictionary<string, EntityMetadata> metadataDict;
        private DslOptionLabelResolver labelResolver;
        private Dictionary<string, List<BusinessRuleInfo>> businessRulesDict = new Dictionary<string, List<BusinessRuleInfo>>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, List<FormInfo>> formsDict = new Dictionary<string, List<FormInfo>>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, List<ViewInfo>> viewsDict = new Dictionary<string, List<ViewInfo>>(StringComparer.OrdinalIgnoreCase);
        private List<EntityDocSummary> entitySummaries = new List<EntityDocSummary>();
        private List<string> serverCodeFiles = new List<string>();
        private Dictionary<string, string> entityIconFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private SolutionDocsSummary solutionDocs = new SolutionDocsSummary();
        private TimeSpan userTimeZoneOffset = TimeSpan.Zero;
        private bool useAzdoMermaid;

        private string MermaidOpen => useAzdoMermaid ? ":::mermaid" : "```mermaid";
        private string MermaidClose => useAzdoMermaid ? ":::" : "```";

        private class EntityDocSummary
        {
            public string DisplayName { get; set; }
            public string SchemaName { get; set; }
            public string LogicalName { get; set; }
            public string FileName { get; set; }
            public string IconRelativePath { get; set; }
            public string EntityType { get; set; }
            public string Ownership { get; set; }
            public int CustomColumnsCount { get; set; }
            public int BusinessRulesCount { get; set; }
            public List<string> BusinessRuleNames { get; set; } = new List<string>();
            public int CalculatedCount { get; set; }
            public int RollupCount { get; set; }
            public int PowerFxCount { get; set; }
            public int FormsCount { get; set; }
            public int ViewsCount { get; set; }
            public int ServerCodeCount { get; set; }
        }

        private sealed class SolutionSubcomponentScope
        {
            public HashSet<Guid> AttributeIds { get; } = new HashSet<Guid>();
            public HashSet<Guid> RelationshipIds { get; } = new HashSet<Guid>();
            public HashSet<Guid> KeyIds { get; } = new HashSet<Guid>();
            public HashSet<Guid> FormIds { get; } = new HashSet<Guid>();
            public HashSet<Guid> ViewIds { get; } = new HashSet<Guid>();
            public HashSet<Guid> WorkflowIds { get; } = new HashSet<Guid>();
        }

        private bool IsSubcomponentsOnly(string entityLogicalName) =>
            !string.IsNullOrWhiteSpace(entityLogicalName) && !entitiesIncludeAll.Contains(entityLogicalName);

        private bool IsRelationshipInSolution(string currentEntity, OneToManyRelationshipMetadata rel)
        {
            if (!IsSubcomponentsOnly(currentEntity)) return true;
            if (rel.MetadataId.HasValue && subcomponentScope.RelationshipIds.Contains(rel.MetadataId.Value)) return true;
            // A 1-N / N-1 relationship is owned by its ReferencingEntity (the N-side with the lookup).
            // When an include-all entity in the solution has a custom lookup pointing to this subcomponents-only entity,
            // Dataverse does not emit a separate componenttype=10 row, so keep it on the 1-N side.
            if (!string.Equals(rel.ReferencingEntity, currentEntity, StringComparison.OrdinalIgnoreCase))
                return (rel.IsCustomRelationship ?? false) && !string.IsNullOrWhiteSpace(rel.ReferencingEntity) && entitiesIncludeAll.Contains(rel.ReferencingEntity);
            return false;
        }

        private bool IsRelationshipInSolution(string currentEntity, ManyToManyRelationshipMetadata rel)
        {
            if (!IsSubcomponentsOnly(currentEntity)) return true;
            if (rel.MetadataId.HasValue && subcomponentScope.RelationshipIds.Contains(rel.MetadataId.Value)) return true;
            var otherEntity = string.Equals(rel.Entity1LogicalName, currentEntity, StringComparison.OrdinalIgnoreCase)
                ? rel.Entity2LogicalName
                : rel.Entity1LogicalName;
            return (rel.IsCustomRelationship ?? false) && !string.IsNullOrWhiteSpace(otherEntity) && entitiesIncludeAll.Contains(otherEntity);
        }

        private class BusinessRuleInfo
        {
            public string Name { get; set; }
            public string Description { get; set; }
            public string StatusCode { get; set; }
            public string Scope { get; set; }
            public string RuleText { get; set; }
        }

        private class FormInfo
        {
            public string Name { get; set; }
            public string FormType { get; set; }
            public string Description { get; set; }
        }

        private class ViewInfo
        {
            public string Name { get; set; }
            public string Description { get; set; }
            public bool IsDefault { get; set; }
        }

        private static string GetToolName()
        {
            return Assembly.GetExecutingAssembly().GetName().Name + ".Tool.Doc";
        }

        private static readonly HashSet<string> PlaceholderDescriptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Click to add description",
            "Click to add description."
        };

        private static string SanitizeDescription(string description)
        {
            if (string.IsNullOrWhiteSpace(description)) return string.Empty;
            var trimmed = description.Trim();
            if (PlaceholderDescriptions.Contains(trimmed)) return string.Empty;
            return trimmed;
        }

        private static EntityMetadata[] ReadEntityMetadata(IOrganizationService service)
        {
            var request = new RetrieveAllEntitiesRequest()
            {
                EntityFilters = EntityFilters.All
            };
            var response = (RetrieveAllEntitiesResponse)service.Execute(request);
            return response.EntityMetadata;
        }

        private static TimeSpan ResolveTimeZoneOffset(string timeZoneInput, IOrganizationService service)
        {
            if (!string.IsNullOrWhiteSpace(timeZoneInput))
            {
                var trimmed = timeZoneInput.Trim();
                if (trimmed.StartsWith("+") || trimmed.StartsWith("-"))
                {
                    if (double.TryParse(trimmed, out var hours))
                        return TimeSpan.FromHours(hours);
                }
                try
                {
                    var tzInfo = TimeZoneInfo.FindSystemTimeZoneById(trimmed);
                    return tzInfo.BaseUtcOffset;
                }
                catch (TimeZoneNotFoundException) { }
            }
            return GetUserTimeZoneOffset(service);
        }

        private static TimeSpan GetUserTimeZoneOffset(IOrganizationService service)
        {
            try
            {
                var whoAmI = (Microsoft.Crm.Sdk.Messages.WhoAmIResponse)service.Execute(new Microsoft.Crm.Sdk.Messages.WhoAmIRequest());
                var userSettings = service.Retrieve("usersettings", whoAmI.UserId, new ColumnSet("timezonecode"));
                var timeZoneCode = userSettings.GetAttributeValue<int?>("timezonecode");
                if (timeZoneCode == null) return TimeSpan.Zero;

                var tzFetch = $@"<fetch top=""1"">
  <entity name=""timezonedefinition"">
    <attribute name=""standardname"" />
    <filter>
      <condition attribute=""timezonecode"" operator=""eq"" value=""{timeZoneCode.Value}"" />
    </filter>
  </entity>
</fetch>";
                var tzRows = service.RetrieveMultiple(new FetchExpression(tzFetch));
                if (tzRows.Entities.Count > 0)
                {
                    var standardName = tzRows.Entities[0].GetAttributeValue<string>("standardname");
                    if (!string.IsNullOrEmpty(standardName))
                    {
                        var tzInfo = TimeZoneInfo.FindSystemTimeZoneById(standardName);
                        return tzInfo.BaseUtcOffset;
                    }
                }
                return TimeSpan.Zero;
            }
            catch
            {
                return TimeSpan.Zero;
            }
        }

        internal static string BuildSolutionFilterXml(IReadOnlyList<string> solutions)
        {
            if (solutions == null || solutions.Count == 0)
                return string.Empty;
            if (solutions.Count == 1)
                return $"<condition attribute=\"uniquename\" operator=\"eq\" value=\"{System.Security.SecurityElement.Escape(solutions[0])}\" />";
            var values = string.Join("", solutions.Select(s => $"<value>{System.Security.SecurityElement.Escape(s)}</value>"));
            return $"<condition attribute=\"uniquename\" operator=\"in\">{values}</condition>";
        }

        internal static string FormatSolutionsTitle(IReadOnlyList<string> solutions)
        {
            if (solutions == null || solutions.Count == 0) return string.Empty;
            return string.Join(", ", solutions.Select(s => $"`{s}`"));
        }

        internal static void Run(
            IOrganizationService service,
            string folder,
            string solutionsInput,
            string timeZone,
            string wikiFormat = "github",
            string codeFolders = null,
            string devOps = null,
            string org = null,
            string project = null)
        {
            if (!Path.IsPathRooted(folder))
                folder = Path.GetFullPath(folder);
            Directory.CreateDirectory(folder);

            var solutions = Commands.ToolDocCommand.ParseSolutions(solutionsInput);
            if (solutions.Count == 0 && !string.IsNullOrWhiteSpace(solutionsInput))
                solutions.Add(solutionsInput.Trim());

            var generatedCodeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(codeFolders))
            {
                var folders = codeFolders
                    .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(f => f.Trim())
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .ToList();
                foreach (var codeFolder in folders)
                {
                    foreach (var generated in TaskDocumentCodeGenerator.Run(codeFolder, folder, devOps, org, project))
                        generatedCodeFiles.Add(generated);
                }
            }

            var instance = new TaskDocumentGenerator
            {
                useAzdoMermaid = string.Equals(wikiFormat?.Trim(), "azdo", StringComparison.OrdinalIgnoreCase)
            };
            instance.Generate(service, folder, solutions, timeZone, generatedCodeFiles, !string.IsNullOrWhiteSpace(codeFolders));
        }

        private void Generate(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            string timeZone,
            HashSet<string> generatedCodeFiles,
            bool codeFoldersProvided)
        {
            userTimeZoneOffset = ResolveTimeZoneOffset(timeZone, service);
            var tzSign = userTimeZoneOffset >= TimeSpan.Zero ? "+" : "";
            var tzSource = string.IsNullOrWhiteSpace(timeZone) ? " (from WhoAmI user settings)" : $" (from input: {timeZone})";
            SpectreLog.ActionWithLevel0("Timezone", $"UTC{tzSign}{userTimeZoneOffset.Hours:D2}:{userTimeZoneOffset.Minutes:D2}{tzSource}");

            EntityMetadata[] entityMetadatas = ReadEntityMetadata(service);
            metadataDict = entityMetadatas.ToDictionary(x => x.LogicalName.ToLower(), x => x);
            labelResolver = new DslOptionLabelResolver(
                primaryEntity: null,
                entityLoader: entityName => metadataDict.TryGetValue(entityName.ToLowerInvariant(), out var found) ? found : null);

            (entities, entitiesIncludeAll) = GetEntityBySolutions(solutions, service);
            subcomponentScope = GetSolutionSubcomponents(solutions, service);
            SolutionOptionSets = GetOptionSetsBySolutions(solutions, service);
            businessRulesDict = GetBusinessRules(service, labelResolver);
            formsDict = GetForms(service);
            viewsDict = GetViews(service);
            entityIconFiles = ExportEntityIcons(service, folder, entities, metadataDict);

            var expectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "README.md",
                "GlobalOptionSet.md",
                "Erd.md"
            };

            if (codeFoldersProvided)
            {
                serverCodeFiles = generatedCodeFiles
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            else if (Directory.Exists(folder))
            {
                serverCodeFiles = Directory.GetFiles(folder, "*.md", SearchOption.TopDirectoryOnly)
                    .Where(IsDocCodeFile)
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            foreach (var sc in serverCodeFiles)
                expectedFiles.Add(sc);

            SpectreLog.ActionWithLevel0("Solutions", $"{string.Join(", ", solutions)} ({entities.Count} entities)");

            foreach (var entity in entities)
            {
                EntityMetadata meta;
                if (metadataDict.TryGetValue(entity.ToLower(), out meta) && (meta.IsIntersect ?? false))
                    continue;
                var entityFileName = $"{entity}.md";
                expectedFiles.Add(entityFileName);
                var fileName = Path.Combine(folder, entityFileName);
                CreateDocumentFile(entity, fileName, entityMetadatas, solutions);
                SpectreLog.ActionWithLevel1("Generated", entityFileName);
            }
            solutionDocs = TaskDocumentSolutionDocs.GenerateAll(
                service,
                folder,
                solutions,
                entities,
                metadataDict,
                GetToolName(),
                (path, wiki) =>
                {
                    var same = IsTheSame(path, wiki, out var lastLine);
                    return (same, lastLine);
                },
                summary => BuildNavigationMarkdown(summary, includeHome: true));
            foreach (var docFile in solutionDocs.GeneratedFiles)
                expectedFiles.Add(docFile);

            var nonHomeNav = BuildNavigationMarkdown(solutionDocs, includeHome: true);
            var solutionsTitle = FormatSolutionsTitle(solutions);
            foreach (var sc in serverCodeFiles)
                TaskDocumentCodeGenerator.UpdateNavigation(Path.Combine(folder, sc), nonHomeNav, solutionsTitle);
            DocumentGlobalOptionSet(Path.Combine(folder, "GlobalOptionSet.md"), nonHomeNav, solutions);
            SpectreLog.ActionWithLevel1("Generated", "GlobalOptionSet.md");
            DocumentErd(Path.Combine(folder, "Erd.md"), entityMetadatas, nonHomeNav, solutions);
            SpectreLog.ActionWithLevel1("Generated", "Erd.md");

            DocumentIndex(Path.Combine(folder, "README.md"), solutions);
            SpectreLog.ActionWithLevel1("Generated", "README.md");

            var orphans = CleanOrphanDocs(folder, expectedFiles, entityIconFiles.Values);
            foreach (var orphan in orphans)
                SpectreLog.ActionWithLevel1("Cleaned orphan", orphan);

            SpectreLog.ActionWithLevel0("Done", folder);
        }

        internal static bool IsDocCodeFile(string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return false;
                var lines = File.ReadLines(filePath).Take(20).ToList();
                if (lines.Count > 0 && lines[0].Trim().Equals("# Document Methods", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (lines.Any(l => l.IndexOf("| **Class** | **Methods** |", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   l.IndexOf("Assembly: `", StringComparison.OrdinalIgnoreCase) >= 0))
                    return true;
                var text = File.ReadAllText(filePath);
                return text.IndexOf(".Tool.DocCode", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsDevKitGeneratedDocFile(string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return false;
                var text = File.ReadAllText(filePath);
                return text.IndexOf(">***This file modified on:***", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf(">This file generated by tool ***", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf(">Generated by tool", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        internal static List<string> CleanOrphanDocs(string folder, HashSet<string> expectedFiles, IEnumerable<string> expectedIconRelPaths = null)
        {
            var removed = new List<string>();
            if (!Directory.Exists(folder)) return removed;

            foreach (var path in Directory.GetFiles(folder, "*.md", SearchOption.TopDirectoryOnly)
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(path);
                if (string.IsNullOrWhiteSpace(fileName) || expectedFiles.Contains(fileName))
                    continue;
                if (!IsDevKitGeneratedDocFile(path))
                    continue;

                try
                {
                    File.Delete(path);
                    removed.Add(fileName);
                }
                catch { /* best-effort cleanup */ }
            }

            // Also clean stale entity icons inside icons/ that are no longer referenced
            var iconsDir = Path.Combine(folder, "icons");
            if (Directory.Exists(iconsDir))
            {
                var expectedIcons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (expectedIconRelPaths != null)
                {
                    foreach (var rel in expectedIconRelPaths)
                    {
                        var name = Path.GetFileName(rel);
                        if (!string.IsNullOrWhiteSpace(name)) expectedIcons.Add(name);
                    }
                }
                foreach (var iconPath in Directory.GetFiles(iconsDir, "*.*", SearchOption.TopDirectoryOnly)
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                {
                    var iconName = Path.GetFileName(iconPath);
                    if (string.IsNullOrWhiteSpace(iconName) || expectedIcons.Contains(iconName))
                        continue;
                    try
                    {
                        File.Delete(iconPath);
                        removed.Add($"icons/{iconName}");
                    }
                    catch { /* best-effort icon cleanup */ }
                }
            }

            return removed;
        }

        private string BuildNavigationMarkdown(SolutionDocsSummary summary, bool includeHome)
        {
            var sb = new StringBuilder();
            if (includeHome)
                sb.Append($"- **Home:** [Home](README.md){NEW_LINE}");

            var solutionNavItems = new List<(string Label, string File)>
            {
                ("Entity Relationship Diagram", "Erd.md"),
                ($"Global OptionSets ({GlobalOptionSet.Count})", "GlobalOptionSet.md")
            };
            if (summary != null)
            {
                if (summary.AppsCount > 0)
                    solutionNavItems.Add(($"Apps ({summary.AppsCount})", TaskDocumentSolutionDocs.AppsFileName));
                if (summary.TotalAutomationsCount > 0)
                    solutionNavItems.Add(($"Automations ({summary.TotalAutomationsCount})", TaskDocumentSolutionDocs.AutomationsFileName));
                if (summary.ConnectionReferencesCount > 0)
                    solutionNavItems.Add(($"Connection References ({summary.ConnectionReferencesCount})", TaskDocumentSolutionDocs.ConnectionReferencesFileName));
                if (summary.CustomApisCount > 0)
                    solutionNavItems.Add(($"Custom APIs ({summary.CustomApisCount})", TaskDocumentSolutionDocs.CustomApisFileName));
                if (summary.EnvironmentVariablesCount > 0)
                    solutionNavItems.Add(($"Environment Variables ({summary.EnvironmentVariablesCount})", TaskDocumentSolutionDocs.EnvironmentVariablesFileName));
                if (summary.FieldSecurityProfilesCount > 0)
                    solutionNavItems.Add(($"Field Security ({summary.FieldSecurityProfilesCount})", TaskDocumentSolutionDocs.FieldSecurityProfilesFileName));
                if (summary.PluginStepsCount > 0 || summary.PluginAssembliesCount > 0)
                    solutionNavItems.Add(($"Plugin Steps ({summary.PluginStepsCount})", TaskDocumentSolutionDocs.PluginStepsFileName));
                if (summary.TotalReportsAndDashboardsCount > 0)
                    solutionNavItems.Add(($"Reports & Dashboards ({summary.TotalReportsAndDashboardsCount})", TaskDocumentSolutionDocs.ReportsAndDashboardsFileName));
                if (summary.SecurityRolesCount > 0)
                    solutionNavItems.Add(($"Security Roles ({summary.SecurityRolesCount})", TaskDocumentSolutionDocs.SecurityRolesFileName));
                if (summary.WebResourcesCount > 0)
                    solutionNavItems.Add(($"Web Resources ({summary.WebResourcesCount})", TaskDocumentSolutionDocs.WebResourcesFileName));
            }

            var orderedSolutionLinks = solutionNavItems
                .OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
                .Select(x => $"[{x.Label}]({x.File})");
            sb.Append($"- **Solutions:** {string.Join(" · ", orderedSolutionLinks)}{NEW_LINE}");

            if (serverCodeFiles.Count > 0)
            {
                var orderedServerLinks = serverCodeFiles
                    .OrderBy(sc => Path.GetFileNameWithoutExtension(sc), StringComparer.OrdinalIgnoreCase)
                    .Select(sc => $"[{Path.GetFileNameWithoutExtension(sc)}]({sc})");
                sb.Append($"- **Server Code:** {string.Join(" · ", orderedServerLinks)}{NEW_LINE}");
            }

            return sb.ToString();
        }

        private void DocumentIndex(string file, IReadOnlyList<string> solutions)
        {
            var tzSign = userTimeZoneOffset >= TimeSpan.Zero ? "+" : "";
            var tzText = $"UTC{tzSign}{userTimeZoneOffset.Hours:D2}:{userTimeZoneOffset.Minutes:D2}";
            var orderedEntities = entitySummaries
                .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var sb = new StringBuilder();
            sb.Append($"# Solution Documentation — {FormatSolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            var metaStats = new List<string>
            {
                $"**Entities:** {orderedEntities.Count}",
                $"**Global OptionSets:** {GlobalOptionSet.Count}"
            };
            if (solutionDocs.TotalAutomationsCount > 0)
                metaStats.Add($"**Automations:** {solutionDocs.TotalAutomationsCount}");
            if (solutionDocs.EnvironmentVariablesCount > 0)
                metaStats.Add($"**Env Vars:** {solutionDocs.EnvironmentVariablesCount}");
            if (solutionDocs.SecurityRolesCount > 0)
                metaStats.Add($"**Security Roles:** {solutionDocs.SecurityRolesCount}");
            if (solutionDocs.CustomApisCount > 0)
                metaStats.Add($"**Custom APIs:** {solutionDocs.CustomApisCount}");
            if (solutionDocs.AppsCount > 0)
                metaStats.Add($"**Apps:** {solutionDocs.AppsCount}");
            if (solutionDocs.WebResourcesCount > 0)
                metaStats.Add($"**Web Resources:** {solutionDocs.WebResourcesCount}");
            if (solutionDocs.PluginStepsCount > 0 || solutionDocs.PluginAssembliesCount > 0)
                metaStats.Add($"**Plugin Steps:** {solutionDocs.PluginStepsCount}");
            if (solutionDocs.TotalReportsAndDashboardsCount > 0)
                metaStats.Add($"**Reports/Dashboards:** {solutionDocs.TotalReportsAndDashboardsCount}");
            if (solutionDocs.FieldSecurityProfilesCount > 0)
                metaStats.Add($"**Field Security:** {solutionDocs.FieldSecurityProfilesCount}");
            if (solutionDocs.ConnectionReferencesCount > 0)
                metaStats.Add($"**Connection Refs:** {solutionDocs.ConnectionReferencesCount}");
            metaStats.Add($"**Server-Side Assemblies:** {serverCodeFiles.Count}");
            metaStats.Add($"**Timezone:** {tzText}");
            sb.Append($"> {string.Join(" · ", metaStats)}{NEW_LINE}{NEW_LINE}");

            sb.Append($"## Quick Navigation{NEW_LINE}");
            sb.Append(BuildNavigationMarkdown(solutionDocs, includeHome: false));
            sb.Append(NEW_LINE);

            sb.Append($"## Entities Summary ({orderedEntities.Count}){NEW_LINE}");
            sb.Append($"|**#**|**Entity**|**Schema**|**Type**|**Ownership**|**Custom Cols**|**BR**|**Calculated**|**Rollup**|**Power Fx**|**Forms**|**Views**|**Server Code**|{NEW_LINE}");
            sb.Append($"|:-:|:-|:-|:-|:-|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|{NEW_LINE}");
            for (var idx = 0; idx < orderedEntities.Count; idx++)
            {
                var e = orderedEntities[idx];
                var iconHtml = !string.IsNullOrWhiteSpace(e.IconRelativePath)
                    ? $"<img src=\"{e.IconRelativePath}\" width=\"18\" height=\"18\" alt=\"\" /> "
                    : string.Empty;
                sb.Append($"|{idx + 1}|{iconHtml}[{e.DisplayName}]({e.FileName})|`{e.SchemaName}`|`{e.EntityType}`|`{e.Ownership}`|{e.CustomColumnsCount}|{e.BusinessRulesCount}|{e.CalculatedCount}|{e.RollupCount}|{e.PowerFxCount}|{e.FormsCount}|{e.ViewsCount}|{e.ServerCodeCount}|{NEW_LINE}");
            }
            sb.Append(NEW_LINE);

            var brEntities = orderedEntities.Where(e => e.BusinessRulesCount > 0).ToList();
            var calcEntities = orderedEntities.Where(e => e.CalculatedCount > 0).ToList();
            var rollupEntities = orderedEntities.Where(e => e.RollupCount > 0).ToList();
            var fxEntities = orderedEntities.Where(e => e.PowerFxCount > 0).ToList();

            var totalBr = brEntities.Sum(e => e.BusinessRulesCount);
            var totalCalc = calcEntities.Sum(e => e.CalculatedCount);
            var totalRollup = rollupEntities.Sum(e => e.RollupCount);
            var totalFx = fxEntities.Sum(e => e.PowerFxCount);

            if (totalBr > 0 || totalCalc > 0 || totalRollup > 0 || totalFx > 0)
            {
                sb.Append($"## Business Logic Index{NEW_LINE}");
                if (totalBr > 0)
                    sb.Append($"- **Business Rules ({totalBr}):** {string.Join(" · ", brEntities.Select(e => $"[{e.DisplayName} ({e.BusinessRulesCount})]({e.FileName}#business-rules)"))}{NEW_LINE}");
                if (totalCalc > 0)
                    sb.Append($"- **Calculated Columns ({totalCalc}):** {string.Join(" · ", calcEntities.Select(e => $"[{e.DisplayName} ({e.CalculatedCount})]({e.FileName}#calculated-columns)"))}{NEW_LINE}");
                if (totalRollup > 0)
                    sb.Append($"- **Rollup Columns ({totalRollup}):** {string.Join(" · ", rollupEntities.Select(e => $"[{e.DisplayName} ({e.RollupCount})]({e.FileName}#rollup-columns)"))}{NEW_LINE}");
                if (totalFx > 0)
                    sb.Append($"- **Power Fx Columns ({totalFx}):** {string.Join(" · ", fxEntities.Select(e => $"[{e.DisplayName} ({e.PowerFxCount})]({e.FileName}#power-fx-columns)"))}{NEW_LINE}");
            }

            sb.Append($"{NEW_LINE}---{NEW_LINE}");
            var wikiResult = sb.ToString();
            if (!IsTheSame(file, wikiResult, out _))
            {
                wikiResult += $">***This file modified on:*** ";
                wikiResult += $"```{DateTime.Now.ToString("yyyy-MMM-dd HH:mm:ss")}```";
                File.WriteAllText(file, wikiResult, Encoding.UTF8);
            }
        }

        private void DocumentErd(string file, EntityMetadata[] entityMetadatas, string navMarkdown, IReadOnlyList<string> solutions)
        {
            var solutionEntitySet = new HashSet<string>(entities, StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            sb.Append($"# Entity Relationship Diagram — {FormatSolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append(navMarkdown);
            sb.Append(NEW_LINE);
            sb.Append($"{MermaidOpen}{NEW_LINE}");
            sb.Append($"classDiagram{NEW_LINE}");
            sb.Append($"{TAB}direction LR{NEW_LINE}");

            var allLookupSchemas = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entity in entities)
            {
                EntityMetadata metadata;
                if (!metadataDict.TryGetValue(entity.ToLower(), out metadata)) continue;
                if (metadata.IsIntersect ?? false) continue;
                var subOnly = IsSubcomponentsOnly(metadata.LogicalName);
                AppendErdClassDef(sb, metadata, solutionEntitySet, subOnly, subcomponentScope.AttributeIds);
                allLookupSchemas[entity] = CollectLookupSchemaNames(metadata, solutionEntitySet, subOnly, subcomponentScope.AttributeIds);
            }

            foreach (var entity in entities)
            {
                EntityMetadata metadata;
                if (!metadataDict.TryGetValue(entity.ToLower(), out metadata)) continue;
                if (metadata.IsIntersect ?? false) continue;
                var lookups = allLookupSchemas[entity];
                AppendErdEdges(sb, metadata, metadata.SchemaName, metadataDict, lookups, solutionEntitySet);
            }

            var intersectEdges = new List<string>();
            foreach (var entity in entities)
            {
                EntityMetadata metadata;
                if (!metadataDict.TryGetValue(entity.ToLower(), out metadata)) continue;
                if (metadata.IsIntersect ?? false)
                {
                    var intersectRelationship = entityMetadatas
                        .SelectMany(e => e.ManyToManyRelationships)
                        .FirstOrDefault(r => r.IntersectEntityName == metadata.LogicalName);
                    var referencingEntity = intersectRelationship?.Entity1LogicalName ?? "";
                    var referencedEntity = intersectRelationship?.Entity2LogicalName ?? "";
                    if (!string.IsNullOrEmpty(referencingEntity) && !string.IsNullOrEmpty(referencedEntity) &&
                        solutionEntitySet.Contains(referencingEntity) && solutionEntitySet.Contains(referencedEntity))
                    {
                        EntityMetadata entity1Metadata;
                        metadataDict.TryGetValue(referencingEntity.ToLower(), out entity1Metadata);
                        EntityMetadata entity2Metadata;
                        metadataDict.TryGetValue(referencedEntity.ToLower(), out entity2Metadata);
                        if (entity1Metadata != null && entity2Metadata != null)
                        {
                            intersectEdges.Add($"{TAB}{entity1Metadata.SchemaName} \"N\" <--> \"N\" {entity2Metadata.SchemaName}{NEW_LINE}");
                        }
                    }
                }
            }
            foreach (var edge in intersectEdges.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                sb.Append(edge);
            }

            sb.Append($"{MermaidClose}{NEW_LINE}");
            sb.Append($"{NEW_LINE}---{NEW_LINE}");
            var wikiResult = sb.ToString();
            if (!IsTheSame(file, wikiResult, out _))
            {
                wikiResult += $">***This file modified on:*** ";
                wikiResult += $"```{DateTime.Now.ToString("yyyy-MMM-dd HH:mm:ss")}```";
                File.WriteAllText(file, wikiResult, Encoding.UTF8);
            }
        }

        private void DocumentGlobalOptionSet(string file, string navMarkdown, IReadOnlyList<string> solutions)
        {
            var sb = new StringBuilder();
            sb.Append($"# Global OptionSets — {FormatSolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append(navMarkdown);
            sb.Append(NEW_LINE);
            foreach (var attribute in GlobalOptionSet.OrderBy(x => x.OptionSet.Name, StringComparer.OrdinalIgnoreCase))
            {
                var optionset = (EnumAttributeMetadata)attribute;
                var optCount = optionset.OptionSet.Options.Count;
                sb.Append($"## {optionset.OptionSet.Name}{NEW_LINE}");
                sb.Append($"<details><summary>{optionset.OptionSet.Name} ({optCount})</summary>{NEW_LINE}{NEW_LINE}");
                if (GlobalOptionSetUsage.TryGetValue(optionset.OptionSet.Name, out var usedBy) && usedBy.Count > 0)
                    sb.Append($"> **Used by:** {string.Join(", ", usedBy.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))}{NEW_LINE}{NEW_LINE}");
                foreach (var item in optionset.OptionSet.Options.OrderBy(x => x.Label.ToWikiString(), StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Value))
                    sb.Append($"  * {item.Label.ToWikiString()} [{item.Value}]{NEW_LINE}");
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");
            }
            sb.Append($"---{NEW_LINE}");
            var wiki = sb.ToString();
            if (!IsTheSame(file, wiki, out _))
            {
                wiki += $">***This file modified on:*** ";
                wiki += $"```{DateTime.Now.ToString("yyyy-MMM-dd HH:mm:ss")}```";
                File.WriteAllText(file, wiki, Encoding.UTF8);
            }
        }

        private void CreateDocumentFile(string entityName, string file, EntityMetadata[] entityMetadatas, IReadOnlyList<string> solutions)
        {
            var sb = new StringBuilder();
            EntityMetadata entity;
            if (!metadataDict.TryGetValue(entityName.ToLower(), out entity)) return;
            var displayName = entity.DisplayName.ToWikiString();
            if (string.IsNullOrWhiteSpace(displayName)) displayName = entity.SchemaName;

            var subcomponentsOnly = IsSubcomponentsOnly(entity.LogicalName);
            var rawAttributes = entity.Attributes.ToWikiAttributes();
            var allAttributes = subcomponentsOnly
                ? rawAttributes.Where(a => a.MetadataId.HasValue && subcomponentScope.AttributeIds.Contains(a.MetadataId.Value)).ToList()
                : rawAttributes;
            var customColumns = allAttributes.Where(a => a.IsCustomAttribute == true && !a.LogicalName.EndsWith("_base")).ToList();
            var baseColumns = allAttributes.Where(a => a.IsCustomAttribute == true && a.LogicalName.EndsWith("_base")).ToList();
            var systemColumns = allAttributes.Where(a => a.IsCustomAttribute == false).Concat(baseColumns).OrderBy(a => a.LogicalName, StringComparer.OrdinalIgnoreCase).ToList();

            var calculatedColumns = allAttributes.Where(a => a.SourceType == 1 && !a.LogicalName.EndsWith("_base")).OrderBy(a => a.LogicalName, StringComparer.OrdinalIgnoreCase).ToList();
            var rollupColumns = allAttributes.Where(a => a.SourceType == 2 && !a.LogicalName.EndsWith("_base")).OrderBy(a => a.LogicalName, StringComparer.OrdinalIgnoreCase).ToList();
            var powerFxColumns = allAttributes.Where(a => a.SourceType == 3 && !a.LogicalName.EndsWith("_base")).OrderBy(a => a.LogicalName, StringComparer.OrdinalIgnoreCase).ToList();

            var keysList = entity.Keys
                .Where(k => !subcomponentsOnly || (k.MetadataId.HasValue && subcomponentScope.KeyIds.Contains(k.MetadataId.Value)))
                .OrderBy(x => x.LogicalName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.EntityKeyIndexStatus).ToList();
            var oneToMany = entity.OneToManyRelationships.OrderBy(x => x.ReferencedEntity, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.ReferencingEntity, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.SchemaName, StringComparer.OrdinalIgnoreCase)
                .Where(r => !BlackList.Contains(r.ReferencingEntity) && !BlackList.Contains(r.ReferencedEntity) && !BlackList.Contains(r.ReferencedAttribute) && !BlackList.Contains(r.ReferencingAttribute) && IsRelationshipInSolution(entity.LogicalName, r)).ToList();
            var manyToOne = entity.ManyToOneRelationships.OrderBy(x => x.ReferencingEntity, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.ReferencedEntity, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.SchemaName, StringComparer.OrdinalIgnoreCase)
                .Where(r => !BlackList.Contains(r.ReferencingEntity) && !BlackList.Contains(r.ReferencedEntity) && !BlackList.Contains(r.ReferencedAttribute) && !BlackList.Contains(r.ReferencingAttribute) && IsRelationshipInSolution(entity.LogicalName, r)).ToList();
            var manyToMany = entity.ManyToManyRelationships.OrderBy(x => x.Entity1LogicalName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Entity2LogicalName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.SchemaName, StringComparer.OrdinalIgnoreCase)
                .Where(r => !BlackList.Contains(r.Entity1LogicalName) && !BlackList.Contains(r.Entity1IntersectAttribute) && !BlackList.Contains(r.Entity2LogicalName) && !BlackList.Contains(r.Entity2IntersectAttribute) && IsRelationshipInSolution(entity.LogicalName, r)).ToList();
            var totalRelationships = oneToMany.Count + manyToOne.Count + manyToMany.Count;

            formsDict.TryGetValue(entityName, out var forms);
            viewsDict.TryGetValue(entityName, out var views);
            businessRulesDict.TryGetValue(entityName, out var rules);
            var formsCount = forms?.Count ?? 0;
            var viewsCount = views?.Count ?? 0;
            var rulesCount = rules?.Count ?? 0;

            var (allServerLines, serverCodeClassCount) = CollectServerSideCode(entity, file);

            entityIconFiles.TryGetValue(entity.LogicalName, out var iconRelPath);
            var h1Icon = !string.IsNullOrWhiteSpace(iconRelPath)
                ? $"<img src=\"{iconRelPath}\" width=\"28\" height=\"28\" alt=\"\" /> "
                : string.Empty;

            sb.Append($"# {h1Icon}{displayName} - {entity.SchemaName} - {entity.LogicalName} — {FormatSolutionsTitle(solutions)}{NEW_LINE}");
            var description = entity.Description.ToWikiString();
            if (string.IsNullOrWhiteSpace(description))
                sb.Append($"> *No description provided*{NEW_LINE}");
            else
                sb.Append($">{description}{NEW_LINE}");
            sb.Append(NEW_LINE);

            // Compact 2-line Navigation Bar (all 13 sections always present)
            sb.Append($"- **Schema:** [← Home](README.md) · [Settings](#settings) · [Diagram](#entity-diagram) · [Custom ({customColumns.Count})](#custom-columns) · [System ({systemColumns.Count})](#system-columns) · [Keys ({keysList.Count})](#keys) · [Relationships ({totalRelationships})](#relationships){NEW_LINE}");
            sb.Append($"- **UI & Logic:** [Forms ({formsCount})](#forms) · [Views ({viewsCount})](#views) · [Business Rules ({rulesCount})](#business-rules) · [Calculated ({calculatedColumns.Count})](#calculated-columns) · [Rollup ({rollupColumns.Count})](#rollup-columns) · [Power Fx ({powerFxColumns.Count})](#power-fx-columns) · [Server Code ({serverCodeClassCount})](#server-side-code){NEW_LINE}");
            sb.Append(NEW_LINE);

            // 1. Settings (always visible)
            sb.Append($"## Settings{NEW_LINE}");
            sb.Append($"|**Setting**|**Value**|**Setting**|**Value**{NEW_LINE}");
            sb.Append($"|:-|:-|:-|:-{NEW_LINE}");
            sb.Append($"|Display Name|**```{entity.DisplayName.ToWikiString()}```**|Plural Name|**```{entity.DisplayCollectionName.ToWikiString()}```**{NEW_LINE}");
            sb.Append($"|Schema Name|**```{entity.SchemaName}```**|Logical Name|**```{entity.LogicalName}```**{NEW_LINE}");
            sb.Append($"|Ownership|**```{entity.GetOwnershipTypeName()}```**|Entity Type|**```{entity.GetEntityTypeName()}```**{NEW_LINE}");
            sb.Append($"|Created On|**```{entity.CreatedOn.Value.ToWikiString()}```**| | {NEW_LINE}");
            sb.Append(NEW_LINE);
            sb.Append($"{entity.IsActivity.ToWikiBooleanString()}Activity {entity.IsAuditEnabled.ToWikiBooleanString()}Auditing {entity.IsActivityParty.ToWikiBooleanString()}Regarding {entity.IsQuickCreateEnabled.ToWikiBooleanString()}Quick Create {entity.IsBusinessProcessEnabled?.ToWikiBooleanString()}Process {entity.HasNotes.ToWikiBooleanString()}Notes {entity.HasEmailAddresses.ToWikiBooleanString()}OOB Email {entity.IsDocumentManagementEnabled.ToWikiBooleanString()}Documents {entity.IsDuplicateDetectionEnabled.ToWikiBooleanString()}Duplicate {entity.IsReadOnlyInMobileClient.ToWikiBooleanString()}Read-Only {entity.ChangeTrackingEnabled.ToWikiBooleanString()} Tracking {entity.IsElasticEntity().ToWikiBooleanString()}Elastic {entity.IsVirtualEntity().ToWikiBooleanString()}Virtual{NEW_LINE}");
            sb.Append(NEW_LINE);

            // 2. Entity Diagram (always visible)
            sb.Append($"## Entity Diagram{NEW_LINE}");
            sb.Append($"{MermaidOpen}{NEW_LINE}");
            sb.Append($"classDiagram{NEW_LINE}");
            sb.Append($"{TAB}direction LR{NEW_LINE}");
            var solutionEntitySet = new HashSet<string>(entities, StringComparer.OrdinalIgnoreCase);
            AppendErdClassDef(sb, entity, solutionEntitySet, subcomponentsOnly, subcomponentScope.AttributeIds);
            var miniLookups = CollectLookupSchemaNames(entity, solutionEntitySet, subcomponentsOnly, subcomponentScope.AttributeIds);
            AppendErdEdges(sb, entity, entity.SchemaName, metadataDict, miniLookups, solutionEntitySet);
            sb.Append($"{MermaidClose}{NEW_LINE}{NEW_LINE}");

            // 3. Custom Columns (always visible)
            var i = 1;
            sb.Append($"## Custom Columns{NEW_LINE}");
            if (customColumns.Count > 0)
            {
                sb.Append($"|**#**|**Logical Name**|**Schema Name**|**Display Name**|**Type**|**Field Type**|**Required**|**Searchable**|**Audit**|**Description**|**Created On**{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|:-|:-:|:-:|:-:|:-|:-{NEW_LINE}");
                i = 1;
                foreach (var attribute in customColumns)
                {
                    AddGlobalOptionSets(attribute, entityName);
                    sb.Append(FormatColumnRow(attribute, i) + NEW_LINE);
                    i++;
                }
                sb.Append($"{NEW_LINE}> **Total: {customColumns.Count} custom columns**{NEW_LINE}{NEW_LINE}");
            }
            else
            {
                sb.Append($"> *No custom columns*{NEW_LINE}{NEW_LINE}");
            }

            // 4. System Columns (always collapsed)
            sb.Append($"## System Columns{NEW_LINE}");
            sb.Append($"<details><summary>System Columns ({systemColumns.Count})</summary>{NEW_LINE}{NEW_LINE}");
            if (systemColumns.Count > 0)
            {
                sb.Append($"|**#**|**Logical Name**|**Schema Name**|**Display Name**|**Type**|**Field Type**|**Required**|**Searchable**|**Audit**|**Description**|**Created On**{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|:-|:-:|:-:|:-:|:-|:-{NEW_LINE}");
                i = 1;
                foreach (var attribute in systemColumns)
                {
                    AddGlobalOptionSets(attribute, entityName);
                    sb.Append(FormatColumnRow(attribute, i) + NEW_LINE);
                    i++;
                }
            }
            else
            {
                sb.Append($"> *No system columns*{NEW_LINE}");
            }
            sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");

            // 5. Keys (always collapsed)
            sb.Append($"## Keys{NEW_LINE}");
            sb.Append($"<details><summary>Keys ({keysList.Count})</summary>{NEW_LINE}{NEW_LINE}");
            if (keysList.Any())
            {
                sb.Append($"|**#**|**Display Name**|**Logical Name**|**Columns**|**Status**{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-{NEW_LINE}");
                i = 1;
                foreach (var key in keysList)
                {
                    var line = $"|{i}|{key.DisplayName.ToWikiString()}|{ConvertToFixed25(key.LogicalName)}|{string.Join(",", key.KeyAttributes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))}|```{key.EntityKeyIndexStatus.ToString()}```";
                    sb.Append(line + NEW_LINE);
                    i++;
                }
            }
            else
            {
                sb.Append($"> *No keys*{NEW_LINE}");
            }
            sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");

            // 6. Relationships (always collapsed)
            sb.Append($"## Relationships{NEW_LINE}");
            sb.Append($"<details><summary>Relationships ({totalRelationships})</summary>{NEW_LINE}{NEW_LINE}");
            if (totalRelationships > 0)
            {
                if (oneToMany.Any())
                {
                    sb.Append($"### 1-N ({oneToMany.Count}){NEW_LINE}");
                    sb.Append($"|**#**|**1**|**N**|**Schema Name**{NEW_LINE}");
                    sb.Append($"|:-:|:-|:-|:-{NEW_LINE}");
                    i = 1;
                    foreach (var relationship in oneToMany)
                    {
                        var line = $"|{i}|{EntityWikiLink(relationship.ReferencedEntity)}.{relationship.ReferencedAttribute}|{EntityWikiLink(relationship.ReferencingEntity)}.{relationship.ReferencingAttribute}|{relationship.SchemaName}";
                        sb.Append(line + NEW_LINE);
                        i++;
                    }
                    sb.Append(NEW_LINE);
                }

                if (manyToOne.Any())
                {
                    sb.Append($"### N-1 ({manyToOne.Count}){NEW_LINE}");
                    sb.Append($"|**#**|**N**|**1**|**Schema Name**{NEW_LINE}");
                    sb.Append($"|:-:|:-|:-|:-{NEW_LINE}");
                    i = 1;
                    foreach (var relationship in manyToOne)
                    {
                        var line = $"|{i}|{EntityWikiLink(relationship.ReferencedEntity)}.{relationship.ReferencedAttribute}|{EntityWikiLink(relationship.ReferencingEntity)}.{relationship.ReferencingAttribute}|{relationship.SchemaName}";
                        sb.Append(line + NEW_LINE);
                        i++;
                    }
                    sb.Append(NEW_LINE);
                }

                if (manyToMany.Any())
                {
                    sb.Append($"### N-N ({manyToMany.Count}){NEW_LINE}");
                    sb.Append($"|**#**|**N**|**N**|**Schema Name**{NEW_LINE}");
                    sb.Append($"|:-:|:-|:-|:-{NEW_LINE}");
                    i = 1;
                    foreach (var relationship in manyToMany)
                    {
                        var line = $"|{i}|{EntityWikiLink(relationship.Entity1LogicalName)}.{relationship.Entity1IntersectAttribute}|{EntityWikiLink(relationship.Entity2LogicalName)}.{relationship.Entity2IntersectAttribute}|{relationship.SchemaName}";
                        sb.Append(line + NEW_LINE);
                        i++;
                    }
                    sb.Append(NEW_LINE);
                }
            }
            else
            {
                sb.Append($"> *No relationships*{NEW_LINE}{NEW_LINE}");
            }
            sb.Append($"</details>{NEW_LINE}{NEW_LINE}");

            // 7. Forms (always collapsed)
            sb.Append($"## Forms{NEW_LINE}");
            sb.Append($"<details><summary>Forms ({formsCount})</summary>{NEW_LINE}{NEW_LINE}");
            if (forms != null && forms.Count > 0)
            {
                sb.Append($"|**#**|**Name**|**Form Type**|**Description**{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-{NEW_LINE}");
                var fIdx = 1;
                foreach (var form in forms.OrderBy(f => f.FormType, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Description, StringComparer.OrdinalIgnoreCase))
                {
                    sb.Append($"|{fIdx}|{form.Name}|```{form.FormType}```|{form.Description}{NEW_LINE}");
                    fIdx++;
                }
            }
            else
            {
                sb.Append($"> *No forms*{NEW_LINE}");
            }
            sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");

            // 8. Views (always collapsed)
            sb.Append($"## Views{NEW_LINE}");
            sb.Append($"<details><summary>Views ({viewsCount})</summary>{NEW_LINE}{NEW_LINE}");
            if (views != null && views.Count > 0)
            {
                sb.Append($"|**#**|**Name**|**Default**|**Description**{NEW_LINE}");
                sb.Append($"|:-:|:-|:-:|:-{NEW_LINE}");
                var vIdx = 1;
                foreach (var view in views.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ThenByDescending(v => v.IsDefault).ThenBy(v => v.Description, StringComparer.OrdinalIgnoreCase))
                {
                    sb.Append($"|{vIdx}|{view.Name}|{view.IsDefault.ToWikiBooleanString()}|{view.Description}{NEW_LINE}");
                    vIdx++;
                }
            }
            else
            {
                sb.Append($"> *No views*{NEW_LINE}");
            }
            sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");

            // 9. Business Rules (always collapsed)
            var orderedRuleNames = new List<string>();
            sb.Append($"## Business Rules{NEW_LINE}");
            sb.Append($"<details><summary>Business Rules ({rulesCount})</summary>{NEW_LINE}{NEW_LINE}");
            if (rules != null && rules.Count > 0)
            {
                var orderedRules = rules
                    .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.Scope, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.StatusCode, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.Description, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                orderedRuleNames = orderedRules.Select(r => r.Name).ToList();

                sb.Append($"|**#**|**Name**|**Scope**|**Status**|**Description**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|{NEW_LINE}");
                var brIdx = 1;
                foreach (var rule in orderedRules)
                {
                    sb.Append($"|{brIdx}|{rule.Name}|{rule.Scope}|```{rule.StatusCode}```|{rule.Description}|{NEW_LINE}");
                    brIdx++;
                }
                sb.Append(NEW_LINE);

                foreach (var rule in orderedRules.Where(r => !string.IsNullOrWhiteSpace(r.RuleText)))
                {
                    sb.Append($"### {rule.Name}{NEW_LINE}{NEW_LINE}");
                    sb.Append($"```text{NEW_LINE}");
                    sb.Append(rule.RuleText.Replace("\r\n", "\n").Replace("\n", NEW_LINE));
                    sb.Append($"{NEW_LINE}```{NEW_LINE}{NEW_LINE}");
                }
            }
            else
            {
                sb.Append($"> *No business rules*{NEW_LINE}{NEW_LINE}");
            }
            sb.Append($"</details>{NEW_LINE}{NEW_LINE}");

            // 10. Calculated Columns (always collapsed)
            AppendFormulaSection(
                sb,
                "Calculated Columns",
                "calculated columns",
                entity,
                calculatedColumns,
                attr =>
                {
                    var rawFormula = FormulaColumnSpec.ReadDefinition(attr);
                    return !string.IsNullOrWhiteSpace(rawFormula)
                        ? CalculatedColumnXamlDecompiler.Decompile(rawFormula, labelResolver, entity.LogicalName).FormulaText
                        : string.Empty;
                });

            // 11. Rollup Columns (always collapsed)
            AppendFormulaSection(
                sb,
                "Rollup Columns",
                "rollup columns",
                entity,
                rollupColumns,
                attr =>
                {
                    var rawFormula = FormulaColumnSpec.ReadDefinition(attr);
                    return !string.IsNullOrWhiteSpace(rawFormula)
                        ? RollupColumnXamlDecompiler.Decompile(rawFormula, labelResolver, entity.LogicalName).FormulaText
                        : string.Empty;
                });

            // 12. Power Fx Columns (always collapsed)
            AppendFormulaSection(
                sb,
                "Power Fx Columns",
                "Power Fx columns",
                entity,
                powerFxColumns,
                attr => PowerFxFormulaFormatter.Format(FormulaColumnSpec.ReadDefinition(attr), labelResolver, entity.LogicalName));

            // 13. Server-Side Code (always collapsed)
            sb.Append($"## Server-Side Code{NEW_LINE}");
            sb.Append($"<details><summary>Server-Side Code ({serverCodeClassCount})</summary>{NEW_LINE}{NEW_LINE}");
            if (allServerLines.Count > 0)
            {
                foreach (var l in allServerLines)
                    sb.Append(l + NEW_LINE);
            }
            else
            {
                sb.Append($"> *No server-side code registered*{NEW_LINE}");
            }
            sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");

            entitySummaries.Add(new EntityDocSummary
            {
                DisplayName = displayName,
                SchemaName = entity.SchemaName,
                LogicalName = entity.LogicalName,
                FileName = Path.GetFileName(file),
                IconRelativePath = iconRelPath,
                EntityType = entity.GetEntitySummaryType(),
                Ownership = entity.GetShortOwnershipName(),
                CustomColumnsCount = customColumns.Count,
                BusinessRulesCount = rulesCount,
                BusinessRuleNames = orderedRuleNames,
                CalculatedCount = calculatedColumns.Count,
                RollupCount = rollupColumns.Count,
                PowerFxCount = powerFxColumns.Count,
                FormsCount = formsCount,
                ViewsCount = viewsCount,
                ServerCodeCount = serverCodeClassCount
            });

            sb.Append($"---{NEW_LINE}");
            sb.Append($">Latest entity: ***{entity.LogicalName}*** modified on: ***{entity.ModifiedOn.Value.UtcToUserLocal(userTimeZoneOffset):yyyy-MMM-dd HH:mm:ss}***{NEW_LINE}{NEW_LINE}");
            var latestFieldSource = allAttributes.Count > 0 ? allAttributes : entity.Attributes.ToList();
            var latestField = latestFieldSource
                .Where(x => x.ModifiedOn.HasValue)
                .OrderByDescending(x => x.ModifiedOn)
                .ThenBy(x => x.LogicalName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (latestField != null)
                sb.Append($">Latest field: ***{latestField.LogicalName}*** modified on: ***{latestField.ModifiedOn.Value.UtcToUserLocal(userTimeZoneOffset):yyyy-MMM-dd HH:mm:ss}***{NEW_LINE}{NEW_LINE}");
            var wiki = sb.ToString();
            if (!IsTheSame(file, wiki, out _))
            {
                wiki += $">***This file modified on:*** ";
                wiki += $"```{DateTime.Now.ToString("yyyy-MMM-dd HH:mm:ss")}```";
                File.WriteAllText(file, wiki, Encoding.UTF8);
            }
        }

        private string FormatColumnRow(AttributeMetadata attribute, int index)
        {
            var line = $"|{index}|{ConvertToFixed25(attribute.LogicalName)}{MoreLogicalName(attribute)}|{ConvertToFixed25(attribute.SchemaName)}|{attribute.DisplayName.ToWikiString()}|{GetAttributeType(attribute)}|{GetSourceType(attribute.SourceType)}|{attribute.RequiredLevel.ToWikiBooleanString()}|{attribute.IsSearchable.ToWikiBooleanString()}|{attribute.IsAuditEnabled.ToWikiBooleanString()}|{ConvertToFixed100(attribute.Description.ToWikiString())}|{attribute.CreatedOn?.ToString("yyyy-MM-dd")}";
            if ((attribute.IsPrimaryName ?? false) || (attribute.IsPrimaryId ?? false))
            {
                line = line.Replace("|", "**|**");
                line = line.Substring(3) + "**";
                line = line.Replace("****", "");
            }
            var userLabel = attribute.DisplayName?.UserLocalizedLabel?.Label;
            if (userLabel?.Contains("[") == true && userLabel.Contains("]"))
            {
                line = line.Replace("|", "~~|~~");
                line = line.Substring(3) + "~~";
            }
            return line;
        }

        private string GlobalWikiLink(string name)
        {
            if (GlobalOptionSetNames.Contains(name))
                return $"[{name}](GlobalOptionSet.md#{name})";
            return name;
        }

        private static string ConvertToFixed100(string value)
        {
            if (value == null) return string.Empty;
            if (value.Length <= 100) return value;
            return $"{value.Substring(0, 100)}<br/>{ConvertToFixed100(value.Substring(100))}";
        }

        private static string GetSourceType(int? sourceType)
        {
            if (sourceType == null) return "```Simple```";
            if (sourceType == 1) return "```Calculated```";
            if (sourceType == 2) return "```Rollup```";
            if (sourceType == 3) return "```Power-Fx```";
            if (sourceType == 4) return "```AI Prompt```";
            return "```Simple```";
        }

        private static string MoreLogicalName(AttributeMetadata attribute)
        {
            if (attribute.IsPrimaryId ?? false) return "<br/>```primary id```";
            if (attribute.IsPrimaryName ?? false) return "<br/>```primary name```";
            return string.Empty;
        }

        private static bool IsTheSame(string file, string wiki, out string lastLine)
        {
            lastLine = string.Empty;
            var lines = File.Exists(file) ? File.ReadAllLines(file) : new string[] { };
            if (lines.Length == 0) return string.IsNullOrEmpty(wiki);
            var oldSb = new StringBuilder();
            for (var i = 0; i < lines.Length - 1; i++)
                oldSb.Append(lines[i] + NEW_LINE);
            lastLine = lines[lines.Length - 1];
            var wikiCompare = ConvertToCompare(wiki);
            var oldCompare = ConvertToCompare(oldSb.ToString());
            return wikiCompare == oldCompare;
        }

        private static string ConvertToCompare(string wiki)
        {
            return wiki.Replace(" ", string.Empty)
                .Replace("\r\n", string.Empty)
                .Replace("\r", string.Empty)
                .Replace("\n", string.Empty)
                .Replace("'", string.Empty)
                .Replace("\"", string.Empty);
        }

        private string EntityWikiLink(string name)
        {
            EntityMetadata entity;
            metadataDict.TryGetValue(name.ToLower(), out entity);
            name = entity?.SchemaName ?? name;
            if (entity != null && entities.Contains(entity.LogicalName, StringComparer.OrdinalIgnoreCase))
                return $"[{name}]({name}.md)";
            return name;
        }

        private string GetAttributeType(AttributeMetadata attribute)
        {
            if (attribute is LookupAttributeMetadata lookup)
            {
                var value = attribute.AttributeType.ToWikiOptionSetString();
                value += "<ul>";
                foreach (var item in lookup.Targets.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    value += $"<li>{EntityWikiLink(item)}</li>";
                value += "</ul>";
                return value;
            }
            else if (attribute is StateAttributeMetadata state)
            {
                var value = attribute.AttributeType.ToWikiOptionSetString();
                value += "<ul>";
                foreach (var item in state.OptionSet.Options.OrderBy(x => x.Label.ToWikiString(), StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Value))
                    value += $"<li>{item.Label.ToWikiString()} [{item.Value}]</li>";
                value += "</ul>";
                return value;
            }
            else if (attribute is StatusAttributeMetadata status)
            {
                var value = attribute.AttributeType.ToWikiOptionSetString();
                value += "<ul>";
                foreach (var item in status.OptionSet.Options.OrderBy(x => x.Label.ToWikiString(), StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Value))
                    value += $"<li>{item.Label.ToWikiString()} [{item.Value}]</li>";
                value += "</ul>";
                return value;
            }
            else if (attribute is PicklistAttributeMetadata picklist)
            {
                var value = attribute.AttributeType.ToWikiOptionSetString();
                if (picklist.OptionSet.IsGlobal ?? false)
                {
                    value += "<ul>";
                    value += $"<li>{GlobalWikiLink(picklist.OptionSet.Name)}</li>";
                    value += "</ul>";
                }
                else
                {
                    value += "<ul>";
                    foreach (var item in picklist.OptionSet.Options.OrderBy(x => x.Label.ToWikiString(), StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Value))
                        value += $"<li>{item.Label.ToWikiString()} [{item.Value}]</li>";
                    value += "</ul>";
                }
                return value;
            }
            else if (attribute is MultiSelectPicklistAttributeMetadata picklist2)
            {
                var value = $"MultiPicklist";
                if (picklist2.OptionSet.IsGlobal ?? false)
                {
                    value += "<ul>";
                    value += $"<li>{GlobalWikiLink(picklist2.OptionSet.Name)}</li>";
                    value += "</ul>";
                }
                else
                {
                    value += "<ul>";
                    foreach (var item in picklist2.OptionSet.Options.OrderBy(x => x.Label.ToWikiString(), StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Value))
                        value += $"<li>{item.Label.ToWikiString()} [{item.Value}]</li>";
                    value += "</ul>";
                }
                return value;
            }
            else if (attribute is BooleanAttributeMetadata booleanAttr && booleanAttr.OptionSet != null)
            {
                var trueLabel = booleanAttr.OptionSet.TrueOption?.Label?.ToWikiString();
                var falseLabel = booleanAttr.OptionSet.FalseOption?.Label?.ToWikiString();
                if (!string.IsNullOrWhiteSpace(trueLabel) || !string.IsNullOrWhiteSpace(falseLabel))
                {
                    var trueVal = booleanAttr.OptionSet.TrueOption?.Value ?? 1;
                    var falseVal = booleanAttr.OptionSet.FalseOption?.Value ?? 0;
                    return $"Boolean<ul><li>{trueLabel ?? "True"} [{trueVal}]</li><li>{falseLabel ?? "False"} [{falseVal}]</li></ul>";
                }
                return "Boolean";
            }
            else if (attribute is DateTimeAttributeMetadata datetime)
            {
                if (datetime.DateTimeBehavior == DateTimeBehavior.DateOnly)
                    return "Date";
                return "DateTime";
            }
            else if (attribute is StringAttributeMetadata stringAttribute)
            {
                var autoNum = stringAttribute.AutoNumberFormat;
                if (!string.IsNullOrWhiteSpace(autoNum))
                    return $"{attribute.AttributeType.ToWikiOptionSetString()} ({stringAttribute.MaxLength}, AutoNumber: `{autoNum}`)";
                return $"{attribute.AttributeType.ToWikiOptionSetString()} ({stringAttribute.MaxLength})";
            }
            else if (attribute is MemoAttributeMetadata memoAttribute && memoAttribute.MaxLength.HasValue)
            {
                return $"Memo ({memoAttribute.MaxLength})";
            }
            else if (attribute is DecimalAttributeMetadata decimalAttribute && decimalAttribute.Precision.HasValue)
            {
                return $"Decimal ({decimalAttribute.Precision})";
            }
            else if (attribute is MoneyAttributeMetadata moneyAttribute && moneyAttribute.Precision.HasValue)
            {
                return $"Money ({moneyAttribute.Precision})";
            }
            else if (attribute is DoubleAttributeMetadata doubleAttribute && doubleAttribute.Precision.HasValue)
            {
                return $"Double ({doubleAttribute.Precision})";
            }
            return attribute.AttributeType.ToWikiOptionSetString();
        }

        private void AppendFormulaSection(
            StringBuilder sb,
            string title,
            string emptyLabel,
            EntityMetadata entity,
            List<AttributeMetadata> columns,
            Func<AttributeMetadata, string> resolveDsl)
        {
            sb.Append($"## {title}{NEW_LINE}");
            sb.Append($"<details><summary>{title} ({columns.Count})</summary>{NEW_LINE}{NEW_LINE}");
            if (columns.Any())
            {
                sb.Append($"|**#**|**Logical Name**|**Display Name**|**Type**|**Dependencies**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|{NEW_LINE}");
                var dslEntries = new List<(string LogicalName, string DisplayName, string Dsl)>();
                var idx = 1;
                foreach (var attr in columns)
                {
                    var displayName = attr.DisplayName.ToWikiString();
                    var dsl = resolveDsl(attr);
                    var depsCell = FormatFormulaDependenciesCell(entity, attr);
                    sb.Append($"|{idx}|`{attr.LogicalName}`|{displayName}|{GetAttributeType(attr)}|{depsCell}|{NEW_LINE}");
                    dslEntries.Add((attr.LogicalName, displayName, dsl));
                    idx++;
                }
                sb.Append(NEW_LINE);

                foreach (var entry in dslEntries)
                {
                    var heading = string.IsNullOrWhiteSpace(entry.DisplayName) || string.Equals(entry.DisplayName, entry.LogicalName, StringComparison.OrdinalIgnoreCase)
                        ? $"`{entry.LogicalName}`"
                        : $"`{entry.LogicalName}` — {entry.DisplayName}";
                    sb.Append($"### {heading}{NEW_LINE}{NEW_LINE}");
                    if (string.IsNullOrWhiteSpace(entry.Dsl))
                    {
                        sb.Append($"> *Definition not available*{NEW_LINE}{NEW_LINE}");
                    }
                    else
                    {
                        sb.Append($"```text{NEW_LINE}");
                        sb.Append(entry.Dsl.Replace("\r\n", "\n").Replace("\r", "\n").Trim().Replace("\n", NEW_LINE));
                        sb.Append($"{NEW_LINE}```{NEW_LINE}{NEW_LINE}");
                    }
                }
            }
            else
            {
                sb.Append($"> *No {emptyLabel}*{NEW_LINE}{NEW_LINE}");
            }
            sb.Append($"</details>{NEW_LINE}{NEW_LINE}");
        }

        private const string DefaultSystemIconSvg =
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"#3b82f6\" stroke-width=\"1.8\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><rect x=\"3\" y=\"4\" width=\"18\" height=\"16\" rx=\"2\"/><line x1=\"3\" y1=\"9\" x2=\"21\" y2=\"9\"/><line x1=\"9\" y1=\"9\" x2=\"9\" y2=\"20\"/></svg>";

        private const string DefaultCustomIconSvg =
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"#64748b\" stroke-width=\"1.8\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"M19.439 7.85c-.049.322.059.648.289.878l1.568 1.568c.47.47.706 1.087.706 1.704s-.235 1.233-.706 1.704l-1.611 1.611a.98.98 0 0 1-.837.276c-.47-.07-.802-.48-.968-.925a2.501 2.501 0 1 0-3.214 3.214c.446.166.855.497.925.968a.979.979 0 0 1-.276.837l-1.61 1.61a2.404 2.404 0 0 1-1.705.707 2.402 2.402 0 0 1-1.704-.706l-1.568-1.568a1.026 1.026 0 0 0-.877-.29c-.493.074-.84.504-1.02.968a2.5 2.5 0 1 1-3.237-3.237c.464-.18.894-.527.967-1.02a1.026 1.026 0 0 0-.289-.877l-1.568-1.568A2.402 2.402 0 0 1 1.998 12c0-.617.236-1.234.706-1.704L4.23 8.77c.24-.24.581-.353.917-.303.515.077.877.528 1.073 1.01a2.5 2.5 0 1 0 3.259-3.259c-.482-.196-.933-.558-1.01-1.073-.05-.336.062-.676.303-.917l1.525-1.525A2.402 2.402 0 0 1 12 1.998c.617 0 1.234.236 1.704.706l1.568 1.568c.23.23.556.338.877.29.493-.074.84-.504 1.02-.968a2.5 2.5 0 1 1 3.237 3.237c-.464.18-.894.527-.967 1.02Z\"/></svg>";

        private static Dictionary<string, string> ExportEntityIcons(
            IOrganizationService service,
            string folder,
            List<string> solutionEntities,
            Dictionary<string, EntityMetadata> metadataDict)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (solutionEntities == null || metadataDict == null)
                return result;

            var iconsDir = Path.Combine(folder, "icons");
            try
            {
                // Map icon webresource name -> list of entity logical names using it
                var iconNameToEntities = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var ent in solutionEntities)
                {
                    if (!metadataDict.TryGetValue(ent.ToLowerInvariant(), out var meta)) continue;
                    if (meta.IsIntersect ?? false) continue;
                    var iconName = !string.IsNullOrWhiteSpace(meta.IconVectorName) ? meta.IconVectorName
                        : !string.IsNullOrWhiteSpace(meta.IconMediumName) ? meta.IconMediumName
                        : !string.IsNullOrWhiteSpace(meta.IconSmallName) ? meta.IconSmallName
                        : null;
                    if (string.IsNullOrWhiteSpace(iconName)) continue;

                    if (!iconNameToEntities.TryGetValue(iconName, out var list))
                    {
                        list = new List<string>();
                        iconNameToEntities[iconName] = list;
                    }
                    list.Add(meta.LogicalName);
                }

                if (service != null && iconNameToEntities.Count > 0)
                {
                    var valuesXml = string.Join("", iconNameToEntities.Keys.Select(n => $"<value>{System.Security.SecurityElement.Escape(n)}</value>"));
                    var fetchXml = $@"<fetch>
  <entity name=""webresource"">
    <attribute name=""name"" />
    <attribute name=""webresourcetype"" />
    <attribute name=""content"" />
    <filter>
      <condition attribute=""name"" operator=""in"">
        {valuesXml}
      </condition>
    </filter>
  </entity>
</fetch>";
                    var rows = service.RetrieveMultiple(new FetchExpression(fetchXml));
                    foreach (var row in rows.Entities)
                    {
                        var name = row.GetAttributeValue<string>("name");
                        var base64 = row.GetAttributeValue<string>("content");
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(base64)) continue;
                        if (!iconNameToEntities.TryGetValue(name, out var targetEntities)) continue;

                        byte[] bytes;
                        try { bytes = Convert.FromBase64String(base64); }
                        catch { continue; }
                        if (bytes.Length == 0) continue;

                        var wrType = row.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 11;
                        var ext = wrType switch
                        {
                            5 => ".png",
                            6 => ".jpg",
                            7 => ".gif",
                            10 => ".ico",
                            11 => ".svg",
                            _ => Path.GetExtension(name) is { Length: > 0 } e ? e.ToLowerInvariant() : ".svg"
                        };

                        Directory.CreateDirectory(iconsDir);
                        foreach (var logicalName in targetEntities)
                        {
                            var iconFileName = $"{logicalName}{ext}";
                            var iconPath = Path.Combine(iconsDir, iconFileName);
                            if (!File.Exists(iconPath) || !File.ReadAllBytes(iconPath).SequenceEqual(bytes))
                                File.WriteAllBytes(iconPath, bytes);
                            result[logicalName] = $"icons/{iconFileName}";
                        }
                    }
                }
            }
            catch { /* best-effort custom icon export */ }

            // Fallback default icons: puzzle piece for Custom entities without icon, table icon for System/OOB entities
            var wroteDefaultSystem = false;
            var wroteDefaultCustom = false;
            foreach (var ent in solutionEntities)
            {
                if (!metadataDict.TryGetValue(ent.ToLowerInvariant(), out var meta)) continue;
                if (meta.IsIntersect ?? false) continue;
                if (result.ContainsKey(meta.LogicalName)) continue;

                Directory.CreateDirectory(iconsDir);
                if (meta.IsCustomEntity ?? false)
                {
                    if (!wroteDefaultCustom)
                    {
                        var path = Path.Combine(iconsDir, "_default_custom.svg");
                        if (!File.Exists(path) || !string.Equals(File.ReadAllText(path), DefaultCustomIconSvg, StringComparison.Ordinal))
                            File.WriteAllText(path, DefaultCustomIconSvg, Encoding.UTF8);
                        wroteDefaultCustom = true;
                    }
                    result[meta.LogicalName] = "icons/_default_custom.svg";
                }
                else
                {
                    if (!wroteDefaultSystem)
                    {
                        var path = Path.Combine(iconsDir, "_default_system.svg");
                        if (!File.Exists(path) || !string.Equals(File.ReadAllText(path), DefaultSystemIconSvg, StringComparison.Ordinal))
                            File.WriteAllText(path, DefaultSystemIconSvg, Encoding.UTF8);
                        wroteDefaultSystem = true;
                    }
                    result[meta.LogicalName] = "icons/_default_system.svg";
                }
            }

            return result;
        }

        private static string FormatFormulaDependenciesCell(EntityMetadata entity, AttributeMetadata attr)
        {
            var deps = FormulaReferenceHelper.ExtractDependencies(entity.LogicalName, attr, entity.Attributes);
            if (deps == null) return string.Empty;

            var parts = new List<string>();
            if (deps.TimeDependent) parts.Add("⏱ Time-dependent");
            if (deps.ByTable != null)
            {
                foreach (var t in deps.ByTable)
                {
                    var cols = string.Join(", ", t.Columns.Select(c => $"`{c}`"));
                    if (string.Equals(t.Table, entity.LogicalName, StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(t.ViaLookup))
                        parts.Add(cols);
                    else if (!string.IsNullOrWhiteSpace(t.ViaLookup))
                        parts.Add($"🔗 `{t.ViaLookup}` ({t.Table}): {cols}");
                    else
                        parts.Add($"🔗 `{t.Table}`: {cols}");
                }
            }
            return string.Join("<br/>", parts);
        }

        private (List<string> Lines, int ClassCount) CollectServerSideCode(EntityMetadata entity, string file)
        {
            var allServerLines = new List<string>();
            var classCount = 0;

            var folderDir = Path.GetDirectoryName(file);
            if (!Directory.Exists(folderDir) || serverCodeFiles.Count == 0)
                return (allServerLines, 0);

            foreach (var mdFileName in serverCodeFiles.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var mdFile = Path.Combine(folderDir, mdFileName);
                if (!File.Exists(mdFile)) continue;
                var codeLines = File.ReadAllLines(mdFile);
                var inTargetSection = false;
                var matchedLines = new List<string>();
                var lastHeaderLine = "";
                foreach (var line in codeLines)
                {
                    if (line.StartsWith("## "))
                    {
                        lastHeaderLine = line;
                        var header = line.Substring(3).Trim();
                        var schemaForMatch = entity.SchemaName;
                        var nameWithoutPrefix = schemaForMatch;
                        if ((entity.IsCustomEntity ?? false) && schemaForMatch.Contains("_"))
                            nameWithoutPrefix = schemaForMatch.Substring(schemaForMatch.IndexOf('_') + 1);
                        var pascalName = string.Join("", nameWithoutPrefix
                            .Split('_')
                            .Select(s => s.Length > 0 ? char.ToUpper(s[0]) + s.Substring(1) : s));
                        if (header.IndexOf($".{schemaForMatch}.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            header.IndexOf($".{pascalName}.", StringComparison.OrdinalIgnoreCase) >= 0)
                            inTargetSection = true;
                        else
                            inTargetSection = false;
                    }
                    else if (line.StartsWith("> Target Entity: "))
                    {
                        var rawTarget = line.Substring("> Target Entity: ".Length).Trim();
                        var targetEntity = rawTarget.StartsWith("[", StringComparison.Ordinal) && rawTarget.Contains("]")
                            ? rawTarget.Substring(1, rawTarget.IndexOf(']') - 1).Trim('`', ' ')
                            : rawTarget.Trim('`', ' ');
                        if (string.Equals(targetEntity, entity.SchemaName, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(targetEntity, entity.LogicalName, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!inTargetSection && !string.IsNullOrEmpty(lastHeaderLine))
                            {
                                matchedLines.Add("#" + lastHeaderLine);
                                classCount++;
                            }
                            inTargetSection = true;
                        }
                    }
                    else if (line.TrimStart().StartsWith("---") || line.TrimStart().StartsWith(">Generated by tool"))
                    {
                        inTargetSection = false;
                    }

                    if (inTargetSection)
                    {
                        if (line.TrimStart().StartsWith("<a id=\"", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (line.StartsWith("## "))
                        {
                            matchedLines.Add("#" + line);
                            classCount++;
                        }
                        else
                        {
                            matchedLines.Add(line);
                        }
                    }
                }
                while (matchedLines.Count > 0 && string.IsNullOrWhiteSpace(matchedLines[matchedLines.Count - 1]))
                    matchedLines.RemoveAt(matchedLines.Count - 1);
                if (matchedLines.Count > 0)
                {
                    allServerLines.Add($"> From [{mdFileName}]({mdFileName}){NEW_LINE}{NEW_LINE}");
                    allServerLines.AddRange(matchedLines);
                    allServerLines.Add("");
                }
            }
            return (allServerLines, classCount);
        }

        private static string ConvertToFixed25(string logicalName)
        {
            if (logicalName.Length <= 25) return logicalName;
            return $"{logicalName.Substring(0, 25)}<br/>{logicalName.Substring(25)}";
        }

        private void AddGlobalOptionSets(AttributeMetadata attribute, string entityName)
        {
            if (attribute is EnumAttributeMetadata enumAttr && (enumAttr.OptionSet?.IsGlobal ?? false))
            {
                var osName = enumAttr.OptionSet.Name;
                if (SolutionOptionSets.Contains(osName))
                {
                    if (!GlobalOptionSetNames.Contains(osName))
                    {
                        GlobalOptionSet.Add(enumAttr);
                        GlobalOptionSetNames.Add(osName);
                    }
                    if (!GlobalOptionSetUsage.TryGetValue(osName, out var list))
                    {
                        list = new List<string>();
                        GlobalOptionSetUsage[osName] = list;
                    }
                    list.Add($"[{entityName}]({entityName}.md).`{attribute.LogicalName}`");
                }
            }
        }

        private static (List<string> Entities, HashSet<string> IncludeAllEntities) GetEntityBySolutions(IReadOnlyList<string> solutions, IOrganizationService service)
        {
            var fetchXml = $@"<?xml version=""1.0"" encoding=""utf-16""?>
<fetch version=""1.0"" output-format=""xml-platform"" mapping=""logical"" distinct=""true"">
  <entity name=""solutioncomponent"">
    <attribute name=""rootcomponentbehavior"" />
    <link-entity name=""solution"" from=""solutionid"" to=""solutionid"">
      <filter>
        {BuildSolutionFilterXml(solutions)}
      </filter>
    </link-entity>
    <link-entity name=""entity"" from=""entityid"" to=""objectid"" alias=""entity"">
      <attribute name=""name"" />
      <order attribute=""name"" />
    </link-entity>
  </entity>
</fetch>";
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var includeAll = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rows = service.RetrieveMultiple(new FetchExpression(fetchXml));
            foreach (var row in rows.Entities)
            {
                var entityName = row.GetAttributeValue<AliasedValue>("entity.name")?.Value?.ToString();
                if (string.IsNullOrWhiteSpace(entityName)) continue;
                if (seen.Add(entityName))
                    list.Add(entityName);
                // rootcomponentbehavior: 0 = Include Subcomponents (all objects), 1 = Do not include subcomponents, 2 = Shell only.
                // Null defaults to 0 (include all) for backward compatibility.
                var behavior = row.GetAttributeValue<OptionSetValue>("rootcomponentbehavior")?.Value ?? 0;
                if (behavior == 0)
                    includeAll.Add(entityName);
            }
            return (list, includeAll);
        }

        private static SolutionSubcomponentScope GetSolutionSubcomponents(IReadOnlyList<string> solutions, IOrganizationService service)
        {
            var scope = new SolutionSubcomponentScope();
            try
            {
                var page = 1;
                string pagingCookie = null;
                while (true)
                {
                    var pagingAttr = string.IsNullOrEmpty(pagingCookie)
                        ? $"page=\"{page}\" count=\"5000\""
                        : $"page=\"{page}\" count=\"5000\" paging-cookie=\"{System.Security.SecurityElement.Escape(pagingCookie)}\"";
                    var fetchXml = $@"<fetch {pagingAttr}>
  <entity name=""solutioncomponent"">
    <attribute name=""componenttype"" />
    <attribute name=""objectid"" />
    <filter>
      <condition attribute=""componenttype"" operator=""in"">
        <value>2</value>
        <value>10</value>
        <value>14</value>
        <value>24</value>
        <value>26</value>
        <value>29</value>
        <value>60</value>
      </condition>
    </filter>
    <link-entity name=""solution"" from=""solutionid"" to=""solutionid"">
      <filter>
        {BuildSolutionFilterXml(solutions)}
      </filter>
    </link-entity>
  </entity>
</fetch>";
                    var rows = service.RetrieveMultiple(new FetchExpression(fetchXml));
                    foreach (var row in rows.Entities)
                    {
                        var compType = row.GetAttributeValue<OptionSetValue>("componenttype")?.Value;
                        var objId = row.GetAttributeValue<Guid?>("objectid");
                        if (compType == null || objId == null || objId.Value == Guid.Empty) continue;
                        switch (compType.Value)
                        {
                            case 2: scope.AttributeIds.Add(objId.Value); break;
                            case 10: scope.RelationshipIds.Add(objId.Value); break;
                            case 14: scope.KeyIds.Add(objId.Value); break;
                            case 24:
                            case 60: scope.FormIds.Add(objId.Value); break;
                            case 26: scope.ViewIds.Add(objId.Value); break;
                            case 29: scope.WorkflowIds.Add(objId.Value); break;
                        }
                    }
                    if (!rows.MoreRecords || string.IsNullOrEmpty(rows.PagingCookie))
                        break;
                    pagingCookie = rows.PagingCookie;
                    page++;
                }
            }
            catch { /* best-effort subcomponent scope fetch */ }
            return scope;
        }

        private static HashSet<string> GetOptionSetsBySolutions(IReadOnlyList<string> solutions, IOrganizationService service)
        {
            var fetchXml = $@"<?xml version=""1.0"" encoding=""utf-16""?>
<fetch>
  <entity name=""solutioncomponent"">
    <filter>
      <condition attribute=""componenttype"" operator=""eq"" value=""9"" />
    </filter>
    <link-entity name=""solution"" from=""solutionid"" to=""solutionid"">
      <filter>
        {BuildSolutionFilterXml(solutions)}
      </filter>
    </link-entity>
    <link-entity name=""optionset"" from=""optionsetid"" to=""objectid"" alias=""optionset"">
      <attribute name=""name"" />
    </link-entity>
  </entity>
</fetch>";
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rows = service.RetrieveMultiple(new FetchExpression(fetchXml));
            foreach (var row in rows.Entities)
            {
                var optionsetName = row.GetAttributeValue<AliasedValue>("optionset.name")?.Value?.ToString();
                if (!string.IsNullOrEmpty(optionsetName))
                    set.Add(optionsetName);
            }
            return set;
        }

        private Dictionary<string, List<FormInfo>> GetForms(IOrganizationService service)
        {
            var dict = new Dictionary<string, List<FormInfo>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var fetchXml = @"<?xml version=""1.0"" encoding=""utf-16""?>
<fetch>
  <entity name=""systemform"">
    <attribute name=""formid"" />
    <attribute name=""name"" />
    <attribute name=""objecttypecode"" />
    <attribute name=""type"" />
    <attribute name=""description"" />
    <order attribute=""objecttypecode"" />
    <order attribute=""type"" />
    <filter>
      <condition attribute=""formactivationstate"" operator=""eq"" value=""1"" />
    </filter>
  </entity>
</fetch>";
                var rows = service.RetrieveMultiple(new FetchExpression(fetchXml));
                foreach (var row in rows.Entities)
                {
                    var objectTypeCode = row.GetAttributeValue<string>("objecttypecode");
                    if (string.IsNullOrEmpty(objectTypeCode)) continue;
                    EntityMetadata meta;
                    if (!metadataDict.TryGetValue(objectTypeCode.ToLower(), out meta)) continue;
                    if (!entities.Contains(meta.LogicalName, StringComparer.OrdinalIgnoreCase)) continue;
                    if (IsSubcomponentsOnly(meta.LogicalName))
                    {
                        var formId = row.GetAttributeValue<Guid?>("formid") ?? row.Id;
                        if (formId == Guid.Empty || !subcomponentScope.FormIds.Contains(formId)) continue;
                    }
                    var name = row.GetAttributeValue<string>("name") ?? string.Empty;
                    var description = SanitizeDescription(row.GetAttributeValue<string>("description"));
                    var formType = row.FormattedValues.ContainsKey("type") ? row.FormattedValues["type"] : string.Empty;
                    if (!dict.ContainsKey(meta.LogicalName))
                        dict[meta.LogicalName] = new List<FormInfo>();
                    dict[meta.LogicalName].Add(new FormInfo
                    {
                        Name = name,
                        FormType = formType,
                        Description = description.Replace("\r\n", " ").Replace("\n", " ")
                    });
                }
            }
            catch { /* best-effort form metadata fetch — returns partial dict on failure */ }
            return dict;
        }

        private Dictionary<string, List<ViewInfo>> GetViews(IOrganizationService service)
        {
            var dict = new Dictionary<string, List<ViewInfo>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var fetchXml = @"<?xml version=""1.0"" encoding=""utf-16""?>
<fetch>
  <entity name=""savedquery"">
    <attribute name=""savedqueryid"" />
    <attribute name=""name"" />
    <attribute name=""returnedtypecode"" />
    <attribute name=""description"" />
    <attribute name=""isdefault"" />
    <order attribute=""returnedtypecode"" />
    <filter>
      <condition attribute=""statecode"" operator=""eq"" value=""0"" />
    </filter>
  </entity>
</fetch>";
                var rows = service.RetrieveMultiple(new FetchExpression(fetchXml));
                foreach (var row in rows.Entities)
                {
                    var returnedTypeCode = row.GetAttributeValue<string>("returnedtypecode");
                    if (string.IsNullOrEmpty(returnedTypeCode)) continue;
                    EntityMetadata meta;
                    if (!metadataDict.TryGetValue(returnedTypeCode.ToLower(), out meta)) continue;
                    if (!entities.Contains(meta.LogicalName, StringComparer.OrdinalIgnoreCase)) continue;
                    if (IsSubcomponentsOnly(meta.LogicalName))
                    {
                        var viewId = row.GetAttributeValue<Guid?>("savedqueryid") ?? row.Id;
                        if (viewId == Guid.Empty || !subcomponentScope.ViewIds.Contains(viewId)) continue;
                    }
                    var name = row.GetAttributeValue<string>("name") ?? string.Empty;
                    var description = SanitizeDescription(row.GetAttributeValue<string>("description"));
                    var isDefault = row.GetAttributeValue<bool?>("isdefault") ?? false;
                    if (!dict.ContainsKey(meta.LogicalName))
                        dict[meta.LogicalName] = new List<ViewInfo>();
                    dict[meta.LogicalName].Add(new ViewInfo
                    {
                        Name = name,
                        Description = description.Replace("\r\n", " ").Replace("\n", " "),
                        IsDefault = isDefault
                    });
                }
            }
            catch { /* best-effort view metadata fetch — returns partial dict on failure */ }
            return dict;
        }

        private Dictionary<string, List<BusinessRuleInfo>> GetBusinessRules(IOrganizationService service, DslOptionLabelResolver labelResolver)
        {
            var dict = new Dictionary<string, List<BusinessRuleInfo>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var fetchXml = @"<?xml version=""1.0"" encoding=""utf-16""?>
<fetch>
  <entity name=""workflow"">
    <attribute name=""workflowid"" />
    <attribute name=""name"" />
    <attribute name=""description"" />
    <attribute name=""primaryentity"" />
    <attribute name=""statuscode"" />
    <attribute name=""scope"" />
    <attribute name=""xaml"" />
    <order attribute=""primaryentity"" />
    <filter>
      <condition attribute=""category"" operator=""eq"" value=""2"" />
    </filter>
  </entity>
</fetch>";
                var rows = service.RetrieveMultiple(new FetchExpression(fetchXml));
                foreach (var row in rows.Entities)
                {
                    var primaryEntity = row.GetAttributeValue<string>("primaryentity");
                    if (string.IsNullOrEmpty(primaryEntity)) continue;
                    if (IsSubcomponentsOnly(primaryEntity))
                    {
                        var wfId = row.GetAttributeValue<Guid?>("workflowid") ?? row.Id;
                        if (wfId == Guid.Empty || !subcomponentScope.WorkflowIds.Contains(wfId)) continue;
                    }
                    var name = row.GetAttributeValue<string>("name") ?? string.Empty;
                    var description = SanitizeDescription(row.GetAttributeValue<string>("description"));
                    var statusCode = row.FormattedValues.ContainsKey("statuscode") ? row.FormattedValues["statuscode"] : string.Empty;
                    var scope = row.FormattedValues.ContainsKey("scope") ? row.FormattedValues["scope"] : string.Empty;
                    var xaml = row.GetAttributeValue<string>("xaml");
                    string ruleText = null;
                    if (!string.IsNullOrWhiteSpace(xaml))
                    {
                        var detail = new BusinessRuleDetailEntry { EntityName = primaryEntity, Name = name };
                        BusinessRuleXamlDecompiler.Decompile(xaml, detail, null, labelResolver);
                        ruleText = BusinessRuleTextRenderer.Render(detail.Steps);
                    }
                    if (!dict.ContainsKey(primaryEntity))
                        dict[primaryEntity] = new List<BusinessRuleInfo>();
                    dict[primaryEntity].Add(new BusinessRuleInfo
                    {
                        Name = name,
                        Description = description.Replace("\r\n", " ").Replace("\n", " "),
                        StatusCode = statusCode,
                        Scope = scope,
                        RuleText = ruleText
                    });
                }
            }
            catch { /* best-effort business rules metadata fetch — returns partial dict on failure */ }
            return dict;
        }
    }
}
