using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Tasks.Tool
{
    internal sealed class SolutionDocsSummary
    {
        public int ClassicWorkflowsCount { get; set; }
        public int CloudFlowsCount { get; set; }
        public int BusinessProcessFlowsCount { get; set; }
        public int EnvironmentVariablesCount { get; set; }
        public int SecurityRolesCount { get; set; }
        public int CustomApisCount { get; set; }
        public int AppsCount { get; set; }
        public int WebResourcesCount { get; set; }
        public int PluginAssembliesCount { get; set; }
        public int PluginStepsCount { get; set; }
        public int ReportsCount { get; set; }
        public int DashboardsCount { get; set; }
        public int CanvasAppsCount { get; set; }
        public int FieldSecurityProfilesCount { get; set; }
        public int ConnectionReferencesCount { get; set; }

        public int TotalAutomationsCount => ClassicWorkflowsCount + CloudFlowsCount + BusinessProcessFlowsCount;
        public int TotalReportsAndDashboardsCount => ReportsCount + DashboardsCount + CanvasAppsCount;
        public List<string> GeneratedFiles { get; } = new List<string>();
    }

    internal static partial class TaskDocumentSolutionDocs
    {
        private const string NEW_LINE = "\r\n";

        internal const string AutomationsFileName = "Automations.md";
        internal const string EnvironmentVariablesFileName = "EnvironmentVariables.md";
        internal const string SecurityRolesFileName = "SecurityRoles.md";
        internal const string CustomApisFileName = "CustomApis.md";
        internal const string AppsFileName = "Apps.md";
        internal const string WebResourcesFileName = "WebResources.md";
        internal const string PluginStepsFileName = "PluginSteps.md";
        internal const string ReportsAndDashboardsFileName = "ReportsAndDashboards.md";
        internal const string FieldSecurityProfilesFileName = "FieldSecurityProfiles.md";
        internal const string ConnectionReferencesFileName = "ConnectionReferences.md";

        private static readonly Dictionary<int, string> EnvVarTypeMap = new Dictionary<int, string>
        {
            [100000000] = "String",
            [100000001] = "Number",
            [100000002] = "Boolean",
            [100000003] = "JSON",
            [100000004] = "Data Source",
            [100000005] = "Secret"
        };

        private static readonly Dictionary<int, string> CustomApiParamTypeMap = new Dictionary<int, string>
        {
            [0] = "Boolean",
            [1] = "DateTime",
            [2] = "Decimal",
            [3] = "Entity",
            [4] = "EntityCollection",
            [5] = "EntityReference",
            [6] = "Float",
            [7] = "Integer",
            [8] = "Money",
            [9] = "Picklist",
            [10] = "String",
            [11] = "StringArray",
            [12] = "Guid"
        };

        private static readonly Dictionary<int, string> CustomApiBindingTypeMap = new Dictionary<int, string>
        {
            [0] = "Global",
            [1] = "Entity",
            [2] = "EntityCollection"
        };

        private static readonly Dictionary<int, string> CustomApiProcessingTypeMap = new Dictionary<int, string>
        {
            [0] = "None",
            [1] = "Async Only",
            [2] = "Sync and Async"
        };

        private static readonly Dictionary<int, string> BpfStageCategoryMap = new Dictionary<int, string>
        {
            [0] = "Qualify",
            [1] = "Develop",
            [2] = "Propose",
            [3] = "Close",
            [4] = "Identify",
            [5] = "Research",
            [6] = "Resolve",
            [7] = "Approval"
        };

        private static readonly string[] CrudRights = { "Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share" };

        internal static SolutionDocsSummary GenerateAll(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            IReadOnlyList<string> solutionEntities,
            IReadOnlyDictionary<string, EntityMetadata> metadataDict,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent)
        {
            var summary = new SolutionDocsSummary();
            if (service == null || solutions == null || solutions.Count == 0)
                return summary;

            GenerateAutomations(service, folder, solutions, toolName, compareContent, summary);
            GenerateEnvironmentVariables(service, folder, solutions, toolName, compareContent, summary);
            GenerateSecurityRoles(service, folder, solutions, solutionEntities, metadataDict, toolName, compareContent, summary);
            GenerateCustomApis(service, folder, solutions, toolName, compareContent, summary);
            GenerateApps(service, folder, solutions, solutionEntities, toolName, compareContent, summary);
            GenerateWebResources(service, folder, solutions, solutionEntities, metadataDict, toolName, compareContent, summary);
            GeneratePluginSteps(service, folder, solutions, solutionEntities, toolName, compareContent, summary);
            GenerateReportsAndDashboards(service, folder, solutions, toolName, compareContent, summary);
            GenerateFieldSecurityProfiles(service, folder, solutions, solutionEntities, toolName, compareContent, summary);
            GenerateConnectionReferences(service, folder, solutions, toolName, compareContent, summary);

            return summary;
        }

        private static string SolutionFilterXml(IReadOnlyList<string> solutions) =>
            TaskDocumentGenerator.BuildSolutionFilterXml(solutions);

        private static string SolutionsTitle(IReadOnlyList<string> solutions) =>
            TaskDocumentGenerator.FormatSolutionsTitle(solutions);

        // ── 1. Automations.md ─────────────────────────────────────────────────────────

        private static void GenerateAutomations(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var workflows = FetchSolutionWorkflows(service, solutions);
            var classicWorkflows = workflows.Where(w => w.Category == 0)
                .OrderBy(w => w.PrimaryEntity, StringComparer.OrdinalIgnoreCase)
                .ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var cloudFlows = workflows.Where(w => w.Category == 5)
                .OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var bpfs = workflows.Where(w => w.Category == 4)
                .OrderBy(w => w.PrimaryEntity, StringComparer.OrdinalIgnoreCase)
                .ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            summary.ClassicWorkflowsCount = classicWorkflows.Count;
            summary.CloudFlowsCount = cloudFlows.Count;
            summary.BusinessProcessFlowsCount = bpfs.Count;

            if (summary.TotalAutomationsCount == 0)
                return;

            var bpfStages = bpfs.Count > 0 ? FetchBpfStages(service, bpfs) : new Dictionary<Guid, List<string>>();

            var sb = new StringBuilder();
            sb.Append($"# Automations — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");
            var navSections = new List<string>();
            if (classicWorkflows.Count > 0) navSections.Add($"[Classic Workflows ({classicWorkflows.Count})](#classic-workflows)");
            if (cloudFlows.Count > 0) navSections.Add($"[Cloud Flows ({cloudFlows.Count})](#cloud-flows)");
            if (bpfs.Count > 0) navSections.Add($"[Business Process Flows ({bpfs.Count})](#business-process-flows)");
            if (navSections.Count > 0)
                sb.Append($"- **Sections:** {string.Join(" · ", navSections)}{NEW_LINE}{NEW_LINE}");

            // Classic Workflows
            if (classicWorkflows.Count > 0)
            {
                sb.Append($"## Classic Workflows{NEW_LINE}");
                sb.Append($"<details><summary>Classic Workflows ({classicWorkflows.Count})</summary>{NEW_LINE}{NEW_LINE}");
                sb.Append($"|**#**|**Name**|**Entity**|**Mode**|**Scope**|**Triggers**|**Status**|**Description**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|:-|:-|:-|{NEW_LINE}");
                for (var i = 0; i < classicWorkflows.Count; i++)
                {
                    var wf = classicWorkflows[i];
                    sb.Append($"|{i + 1}|{EscapeCell(wf.Name)}|`{wf.PrimaryEntity}`|`{wf.Mode}`|{wf.Scope}|{EscapeCell(wf.Triggers)}|`{wf.Status}`|{EscapeCell(wf.Description)}|{NEW_LINE}");
                }
                sb.Append(NEW_LINE);

                foreach (var wf in classicWorkflows.Where(w => !string.IsNullOrWhiteSpace(w.DslText)))
                {
                    sb.Append($"### {EscapeCell(wf.Name)}{NEW_LINE}{NEW_LINE}");
                    sb.Append($"```text{NEW_LINE}");
                    sb.Append(wf.DslText.Replace("\r\n", "\n").Replace("\n", NEW_LINE));
                    sb.Append($"{NEW_LINE}```{NEW_LINE}{NEW_LINE}");
                }
                sb.Append($"</details>{NEW_LINE}{NEW_LINE}");
            }

            // Cloud Flows
            if (cloudFlows.Count > 0)
            {
                sb.Append($"## Cloud Flows{NEW_LINE}");
                sb.Append($"<details><summary>Cloud Flows ({cloudFlows.Count})</summary>{NEW_LINE}{NEW_LINE}");
                sb.Append($"|**#**|**Name**|**Trigger**|**Actions**|**Connection Refs**|**Status**|**Description**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-:|:-|:-|:-|{NEW_LINE}");
                for (var i = 0; i < cloudFlows.Count; i++)
                {
                    var flow = cloudFlows[i];
                    var parsed = ParseCloudFlowSummary(flow.ClientData);
                    sb.Append($"|{i + 1}|{EscapeCell(flow.Name)}|{EscapeCell(parsed.Trigger)}|{parsed.ActionCount}|{EscapeCell(parsed.ConnectionRefs)}|`{flow.Status}`|{EscapeCell(flow.Description)}|{NEW_LINE}");
                }
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");
            }

            // Business Process Flows
            if (bpfs.Count > 0)
            {
                sb.Append($"## Business Process Flows{NEW_LINE}");
                sb.Append($"<details><summary>Business Process Flows ({bpfs.Count})</summary>{NEW_LINE}{NEW_LINE}");
                sb.Append($"|**#**|**Name**|**Primary Entity**|**Stages**|**Status**|**Description**|{NEW_LINE}");
                sb.Append($"|:-:|:-|:-|:-|:-|:-|{NEW_LINE}");
                for (var i = 0; i < bpfs.Count; i++)
                {
                    var bpf = bpfs[i];
                    bpfStages.TryGetValue(bpf.Id, out var stages);
                    var stageText = stages != null && stages.Count > 0 ? string.Join(" → ", stages) : "*No stages*";
                    sb.Append($"|{i + 1}|{EscapeCell(bpf.Name)}|`{bpf.PrimaryEntity}`|{EscapeCell(stageText)}|`{bpf.Status}`|{EscapeCell(bpf.Description)}|{NEW_LINE}");
                }
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");
            }

            WriteDocFile(Path.Combine(folder, AutomationsFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(AutomationsFileName);
            SpectreLog.ActionWithLevel1("Generated", AutomationsFileName);
        }

        private static List<WorkflowDocRow> FetchSolutionWorkflows(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<WorkflowDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""workflow"">
    <attribute name=""workflowid"" />
    <attribute name=""name"" />
    <attribute name=""category"" />
    <attribute name=""primaryentity"" />
    <attribute name=""mode"" />
    <attribute name=""scope"" />
    <attribute name=""statecode"" />
    <attribute name=""statuscode"" />
    <attribute name=""triggeroncreate"" />
    <attribute name=""triggerondelete"" />
    <attribute name=""triggeronupdateattributelist"" />
    <attribute name=""ondemand"" />
    <attribute name=""description"" />
    <attribute name=""xaml"" />
    <attribute name=""clientdata"" />
    <filter>
      <condition attribute=""type"" operator=""eq"" value=""1"" />
      <condition attribute=""category"" operator=""in"">
        <value>0</value>
        <value>4</value>
        <value>5</value>
      </condition>
    </filter>
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""workflowid"" alias=""sc"">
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
                foreach (var entity in result.Entities)
                {
                    var id = entity.Id;
                    if (id == Guid.Empty)
                        id = entity.GetAttributeValue<Guid>("workflowid");
                    if (id != Guid.Empty && !seen.Add(id))
                        continue;

                    var category = entity.GetAttributeValue<OptionSetValue>("category")?.Value ?? -1;
                    var name = entity.GetAttributeValue<string>("name") ?? string.Empty;
                    var primaryEntity = entity.GetAttributeValue<string>("primaryentity") ?? string.Empty;
                    var mode = entity.FormattedValues.ContainsKey("mode")
                        ? entity.FormattedValues["mode"]
                        : (entity.GetAttributeValue<OptionSetValue>("mode")?.Value == 1 ? "Real-time" : "Background");
                    var scope = entity.FormattedValues.ContainsKey("scope") ? entity.FormattedValues["scope"] : string.Empty;
                    var status = entity.FormattedValues.ContainsKey("statecode")
                        ? entity.FormattedValues["statecode"]
                        : (entity.FormattedValues.ContainsKey("statuscode") ? entity.FormattedValues["statuscode"] : string.Empty);
                    var desc = SanitizeDescription(entity.GetAttributeValue<string>("description"));
                    var xaml = entity.GetAttributeValue<string>("xaml");
                    var clientData = entity.GetAttributeValue<string>("clientdata");

                    string dslText = null;
                    if (category == 0 && !string.IsNullOrWhiteSpace(xaml))
                    {
                        var entry = new WorkflowEntry { Name = name, PrimaryEntity = primaryEntity };
                        WorkflowXamlDecompiler.Decompile(xaml, entry);
                        dslText = WorkflowTextRenderer.Render(entry);
                    }

                    rows.Add(new WorkflowDocRow
                    {
                        Id = id,
                        Name = name,
                        Category = category,
                        PrimaryEntity = primaryEntity,
                        Mode = mode,
                        Scope = scope,
                        Triggers = BuildClassicWorkflowTriggers(entity),
                        Status = status,
                        Description = desc,
                        DslText = dslText,
                        ClientData = clientData
                    });
                }
            }
            catch { /* best-effort solution workflow fetch */ }
            return rows;
        }

        private static string BuildClassicWorkflowTriggers(Entity entity)
        {
            var parts = new List<string>();
            if (entity.GetAttributeValue<bool?>("triggeroncreate") == true) parts.Add("Create");
            var updateAttrs = entity.GetAttributeValue<string>("triggeronupdateattributelist");
            if (!string.IsNullOrWhiteSpace(updateAttrs))
            {
                var cols = updateAttrs.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToList();
                parts.Add(cols.Count <= 3
                    ? $"Update ({string.Join(", ", cols)})"
                    : $"Update ({cols.Count} fields)");
            }
            if (entity.GetAttributeValue<bool?>("triggerondelete") == true) parts.Add("Delete");
            if (entity.GetAttributeValue<bool?>("ondemand") == true) parts.Add("On-Demand");
            return parts.Count > 0 ? string.Join(", ", parts) : "—";
        }

        internal static (string Trigger, int ActionCount, string ConnectionRefs) ParseCloudFlowSummary(string clientData)
        {
            var (status, def) = CloudFlowDefinition.Read(clientData, isCompressed: false);
            if (status != "available" || def == null)
                return ("—", 0, "—");

            var triggerParts = new List<string>();
            if (def["triggers"] is JsonArray triggers)
            {
                foreach (var node in triggers.OfType<JsonObject>())
                {
                    var name = node["name"]?.GetValue<string>();
                    var type = node["type"]?.GetValue<string>();
                    var opId = node["operationId"]?.GetValue<string>();
                    var label = !string.IsNullOrWhiteSpace(opId) ? $"{type} (`{opId}`)"
                        : !string.IsNullOrWhiteSpace(type) ? type
                        : name ?? "Trigger";
                    triggerParts.Add(label);
                }
            }

            var actionCount = def["actions"] is JsonArray actions ? CountFlowActions(actions) : 0;

            var connParts = new List<string>();
            if (def["connectionReferences"] is JsonArray connRefs)
            {
                foreach (var node in connRefs.OfType<JsonObject>())
                {
                    var logicalName = node["logicalName"]?.GetValue<string>();
                    var connector = node["connector"]?.GetValue<string>();
                    var display = !string.IsNullOrWhiteSpace(logicalName) ? $"`{logicalName}`"
                        : !string.IsNullOrWhiteSpace(connector) ? $"`{connector}`"
                        : node["name"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(display))
                        connParts.Add(display);
                }
            }

            return (
                triggerParts.Count > 0 ? string.Join(", ", triggerParts) : "—",
                actionCount,
                connParts.Count > 0 ? string.Join(", ", connParts.Distinct(StringComparer.OrdinalIgnoreCase)) : "—"
            );
        }

        private static int CountFlowActions(JsonArray actions)
        {
            var count = 0;
            foreach (var node in actions.OfType<JsonObject>())
            {
                count++;
                if (node["branches"] is JsonArray branches)
                {
                    foreach (var branch in branches.OfType<JsonObject>())
                    {
                        if (branch["actions"] is JsonArray nested)
                            count += CountFlowActions(nested);
                    }
                }
            }
            return count;
        }

        private static Dictionary<Guid, List<string>> FetchBpfStages(IOrganizationService service, List<WorkflowDocRow> bpfs)
        {
            var result = new Dictionary<Guid, List<string>>();
            var bpfIds = bpfs.Select(b => b.Id).Where(id => id != Guid.Empty).Distinct().ToList();
            if (bpfIds.Count == 0) return result;

            try
            {
                var valuesXml = string.Join("", bpfIds.Select(id => $"<value>{id}</value>"));
                var fetchXml = $@"<fetch>
  <entity name=""processstage"">
    <attribute name=""processstageid"" />
    <attribute name=""processid"" />
    <attribute name=""stagename"" />
    <attribute name=""stagecategory"" />
    <attribute name=""primaryentitytypecode"" />
    <filter>
      <condition attribute=""processid"" operator=""in"">
        {valuesXml}
      </condition>
    </filter>
  </entity>
</fetch>";
                var rows = service.RetrieveMultiple(new FetchExpression(fetchXml));
                var rawByProcess = new Dictionary<Guid, List<(Guid StageId, string Label)>>();
                foreach (var e in rows.Entities)
                {
                    var procRef = e.GetAttributeValue<EntityReference>("processid");
                    if (procRef == null) continue;
                    var stageName = e.GetAttributeValue<string>("stagename") ?? "(unnamed)";
                    var entityCode = e.GetAttributeValue<string>("primaryentitytypecode");
                    var catVal = e.GetAttributeValue<OptionSetValue>("stagecategory")?.Value;
                    var catLabel = catVal.HasValue && BpfStageCategoryMap.TryGetValue(catVal.Value, out var lbl) ? lbl : null;

                    var label = !string.IsNullOrWhiteSpace(entityCode)
                        ? $"{stageName} (`{entityCode}`)"
                        : !string.IsNullOrWhiteSpace(catLabel)
                            ? $"{stageName} ({catLabel})"
                            : stageName;

                    if (!rawByProcess.TryGetValue(procRef.Id, out var list))
                    {
                        list = new List<(Guid, string)>();
                        rawByProcess[procRef.Id] = list;
                    }
                    list.Add((e.Id, label));
                }

                foreach (var bpf in bpfs)
                {
                    if (!rawByProcess.TryGetValue(bpf.Id, out var stages)) continue;
                    var order = ParseBpfStageOrder(bpf.ClientData);
                    var orderIndex = new Dictionary<Guid, int>();
                    for (var i = 0; i < order.Count; i++)
                        orderIndex.TryAdd(order[i], i);

                    result[bpf.Id] = stages
                        .OrderBy(s => orderIndex.TryGetValue(s.StageId, out var idx) ? idx : int.MaxValue)
                        .ThenBy(s => s.Label, StringComparer.OrdinalIgnoreCase)
                        .Select(s => s.Label)
                        .ToList();
                }
            }
            catch { /* best-effort BPF stages fetch */ }
            return result;
        }

        private static List<Guid> ParseBpfStageOrder(string clientData)
        {
            var order = new List<Guid>();
            if (string.IsNullOrWhiteSpace(clientData)) return order;
            try
            {
                using var doc = JsonDocument.Parse(clientData);
                CollectBpfStageIds(doc.RootElement, order);
            }
            catch (JsonException) { }
            return order;
        }

        private static void CollectBpfStageIds(JsonElement element, List<Guid> order)
        {
            if (element.ValueKind != JsonValueKind.Object) return;
            if (element.TryGetProperty("__class", out var cls) &&
                cls.ValueKind == JsonValueKind.String &&
                (cls.GetString()?.StartsWith("StageStep:", StringComparison.Ordinal) ?? false) &&
                element.TryGetProperty("stageId", out var sid) &&
                Guid.TryParse(sid.GetString(), out var id))
            {
                order.Add(id);
            }
            if (element.TryGetProperty("steps", out var steps) &&
                steps.ValueKind == JsonValueKind.Object &&
                steps.TryGetProperty("list", out var list) &&
                list.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in list.EnumerateArray())
                    CollectBpfStageIds(child, order);
            }
        }

        // ── 2. EnvironmentVariables.md ────────────────────────────────────────────────

        private static void GenerateEnvironmentVariables(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var vars = FetchSolutionEnvironmentVariables(service, solutions);
            summary.EnvironmentVariablesCount = vars.Count;
            if (vars.Count == 0)
                return;

            var sb = new StringBuilder();
            sb.Append($"# Environment Variables — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");
            sb.Append($"|**#**|**Schema Name**|**Display Name**|**Type**|**Default Value**|**Current Value**|**Description**|{NEW_LINE}");
            sb.Append($"|:-:|:-|:-|:-|:-|:-|:-|{NEW_LINE}");

            for (var i = 0; i < vars.Count; i++)
            {
                var v = vars[i];
                var isSecret = string.Equals(v.Type, "Secret", StringComparison.OrdinalIgnoreCase);
                var defaultDisplay = FormatEnvVarValue(v.DefaultValue, isSecret);
                var currentDisplay = FormatEnvVarValue(v.CurrentValue, isSecret);
                sb.Append($"|{i + 1}|`{EscapeCell(v.SchemaName)}`|{EscapeCell(v.DisplayName)}|`{v.Type}`|{defaultDisplay}|{currentDisplay}|{EscapeCell(v.Description)}|{NEW_LINE}");
            }

            WriteDocFile(Path.Combine(folder, EnvironmentVariablesFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(EnvironmentVariablesFileName);
            SpectreLog.ActionWithLevel1("Generated", EnvironmentVariablesFileName);
        }

        internal static string FormatEnvVarValue(string value, bool isSecret)
        {
            if (string.IsNullOrEmpty(value)) return "—";
            if (isSecret) return "`***`";
            var cleaned = EscapeCell(value);
            if (cleaned.Length > 120)
                cleaned = cleaned.Substring(0, 120) + "…";
            return $"`{cleaned}`";
        }

        private static List<EnvVarDocRow> FetchSolutionEnvironmentVariables(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<EnvVarDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""environmentvariabledefinition"">
    <attribute name=""environmentvariabledefinitionid"" />
    <attribute name=""schemaname"" />
    <attribute name=""displayname"" />
    <attribute name=""type"" />
    <attribute name=""defaultvalue"" />
    <attribute name=""description"" />
    <order attribute=""schemaname"" />
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""environmentvariabledefinitionid"" alias=""sc"">
      <link-entity name=""solution"" from=""solutionid"" to=""solutionid"" alias=""sol"">
        <filter>
          {SolutionFilterXml(solutions)}
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";

                var defResult = service.RetrieveMultiple(new FetchExpression(fetchXml));
                var seen = new HashSet<Guid>();
                var defIds = new List<Guid>();
                foreach (var e in defResult.Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("environmentvariabledefinitionid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;

                    var typeCode = e.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1;
                    var typeLabel = EnvVarTypeMap.TryGetValue(typeCode, out var mapped)
                        ? mapped
                        : (e.FormattedValues.ContainsKey("type") ? e.FormattedValues["type"] : "Unknown");

                    rows.Add(new EnvVarDocRow
                    {
                        Id = id,
                        SchemaName = e.GetAttributeValue<string>("schemaname") ?? string.Empty,
                        DisplayName = e.GetAttributeValue<string>("displayname") ?? string.Empty,
                        Type = typeLabel,
                        DefaultValue = e.GetAttributeValue<string>("defaultvalue") ?? string.Empty,
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    });
                    if (id != Guid.Empty) defIds.Add(id);
                }

                if (defIds.Count > 0)
                {
                    var valuesXml = string.Join("", defIds.Select(id => $"<value>{id}</value>"));
                    var valFetch = $@"<fetch>
  <entity name=""environmentvariablevalue"">
    <attribute name=""environmentvariabledefinitionid"" />
    <attribute name=""value"" />
    <filter>
      <condition attribute=""environmentvariabledefinitionid"" operator=""in"">
        {valuesXml}
      </condition>
    </filter>
  </entity>
</fetch>";
                    var valResult = service.RetrieveMultiple(new FetchExpression(valFetch));
                    var currentByDef = new Dictionary<Guid, string>();
                    foreach (var ve in valResult.Entities)
                    {
                        var defRef = ve.GetAttributeValue<EntityReference>("environmentvariabledefinitionid");
                        if (defRef != null)
                            currentByDef[defRef.Id] = ve.GetAttributeValue<string>("value") ?? string.Empty;
                    }
                    foreach (var row in rows)
                    {
                        if (currentByDef.TryGetValue(row.Id, out var val))
                            row.CurrentValue = val;
                    }
                }
            }
            catch { /* best-effort env var fetch */ }
            return rows.OrderBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ── 3. SecurityRoles.md ───────────────────────────────────────────────────────

        private static void GenerateSecurityRoles(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            IReadOnlyList<string> solutionEntities,
            IReadOnlyDictionary<string, EntityMetadata> metadataDict,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var roles = FetchSolutionSecurityRoles(service, solutions);
            summary.SecurityRolesCount = roles.Count;
            if (roles.Count == 0)
                return;

            var solutionEntitySet = new HashSet<string>(solutionEntities ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            var sb = new StringBuilder();
            sb.Append($"# Security Roles — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");
            sb.Append($"> **Legend:** 🌐 Organization · 🏢 Parent:Child BU · 🏠 Business Unit · 👤 User · — None{NEW_LINE}{NEW_LINE}");

            sb.Append($"## Roles Overview{NEW_LINE}");
            sb.Append($"<details><summary>Roles Overview ({roles.Count})</summary>{NEW_LINE}{NEW_LINE}");
            sb.Append($"|**#**|**Role Name**|**Solution Tables with Access**|**Total Privileges**|{NEW_LINE}");
            sb.Append($"|:-:|:-|:-:|:-:|{NEW_LINE}");

            var roleMatrices = new List<(RoleDocRow Role, Dictionary<string, Dictionary<string, string>> Matrix, int TotalPrivileges)>();
            for (var i = 0; i < roles.Count; i++)
            {
                var role = roles[i];
                var privs = FetchRolePrivileges(service, role.Id);
                var matrix = BuildSolutionCrudMatrix(privs, solutionEntitySet, metadataDict);
                roleMatrices.Add((role, matrix, privs.Count));
                var anchor = ToMarkdownAnchor(role.Name);
                sb.Append($"|{i + 1}|[{EscapeCell(role.Name)}](#{anchor})|{matrix.Count}|{privs.Count}|{NEW_LINE}");
            }
            sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");

            foreach (var (role, matrix, totalPrivs) in roleMatrices)
            {
                sb.Append($"## {EscapeCell(role.Name)}{NEW_LINE}");
                sb.Append($"<details><summary>{EscapeCell(role.Name)} ({matrix.Count} tables)</summary>{NEW_LINE}{NEW_LINE}");
                if (matrix.Count > 0)
                {
                    sb.Append($"|**Entity**|**Create**|**Read**|**Write**|**Delete**|**Append**|**AppendTo**|**Assign**|**Share**|{NEW_LINE}");
                    sb.Append($"|:-|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|{NEW_LINE}");
                    foreach (var kvp in matrix.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        var entityKey = kvp.Key;
                        var rights = kvp.Value;
                        var entityLink = solutionEntitySet.Contains(entityKey) ? $"[{entityKey}]({entityKey}.md)" : $"`{entityKey}`";
                        var cells = CrudRights.Select(r => rights.TryGetValue(r, out var icon) ? icon : "—");
                        sb.Append($"|{entityLink}|{string.Join("|", cells)}|{NEW_LINE}");
                    }
                }
                else
                {
                    sb.Append($"> *No table privileges matching solution entities ({totalPrivs} total privileges on other/system tables)*{NEW_LINE}");
                }
                sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");
            }

            WriteDocFile(Path.Combine(folder, SecurityRolesFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(SecurityRolesFileName);
            SpectreLog.ActionWithLevel1("Generated", SecurityRolesFileName);
        }

        private static List<RoleDocRow> FetchSolutionSecurityRoles(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<RoleDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""role"">
    <attribute name=""roleid"" />
    <attribute name=""name"" />
    <attribute name=""parentroleid"" />
    <order attribute=""name"" />
    <filter>
      <condition attribute=""parentroleid"" operator=""null"" />
    </filter>
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""roleid"" alias=""sc"">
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
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("roleid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;
                    rows.Add(new RoleDocRow
                    {
                        Id = id,
                        Name = e.GetAttributeValue<string>("name") ?? "(unnamed)"
                    });
                }
            }
            catch { /* best-effort security roles fetch */ }
            return rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<(string PrivilegeName, int DepthMask)> FetchRolePrivileges(IOrganizationService service, Guid roleId)
        {
            var list = new List<(string, int)>();
            try
            {
                var page = 1;
                string pagingCookie = null;
                while (true)
                {
                    var cookieAttr = pagingCookie != null ? $" paging-cookie=\"{EscapeXml(pagingCookie)}\"" : "";
                    var fetchXml = $@"<fetch count=""5000"" page=""{page}""{cookieAttr}>
  <entity name=""roleprivileges"">
    <attribute name=""privilegedepthmask"" />
    <link-entity name=""privilege"" from=""privilegeid"" to=""privilegeid"" alias=""priv"">
      <attribute name=""name"" />
    </link-entity>
    <filter>
      <condition attribute=""roleid"" operator=""eq"" value=""{roleId}"" />
    </filter>
  </entity>
</fetch>";
                    var result = service.RetrieveMultiple(new FetchExpression(fetchXml));
                    foreach (var e in result.Entities)
                    {
                        var privName = e.GetAttributeValue<AliasedValue>("priv.name")?.Value?.ToString();
                        var depthMask = e.GetAttributeValue<int?>("privilegedepthmask") ?? 0;
                        if (!string.IsNullOrWhiteSpace(privName))
                            list.Add((privName, depthMask));
                    }
                    if (!result.MoreRecords) break;
                    pagingCookie = result.PagingCookie;
                    page++;
                }
            }
            catch { /* best-effort role privilege fetch */ }
            return list;
        }

        internal static Dictionary<string, Dictionary<string, string>> BuildSolutionCrudMatrix(
            IReadOnlyList<(string PrivilegeName, int DepthMask)> privileges,
            HashSet<string> solutionEntities,
            IReadOnlyDictionary<string, EntityMetadata> metadataDict)
        {
            // Map lowercase privilege entity token -> canonical solution entity logical name
            var tokenToEntity = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (solutionEntities != null)
            {
                foreach (var logicalName in solutionEntities)
                {
                    tokenToEntity[logicalName] = logicalName;
                    if (metadataDict != null && metadataDict.TryGetValue(logicalName.ToLowerInvariant(), out var meta))
                    {
                        if (!string.IsNullOrWhiteSpace(meta.SchemaName))
                            tokenToEntity[meta.SchemaName] = logicalName;
                    }
                }
            }

            var matrix = new Dictionary<string, Dictionary<string, (int Rank, string Icon)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (privName, depthMask) in privileges)
            {
                var (right, entityToken) = ParsePrivilegeName(privName);
                if (right == null || entityToken == null) continue;
                if (!tokenToEntity.TryGetValue(entityToken, out var canonicalEntity)) continue;

                var (rank, icon) = MapDepthIcon(depthMask);
                if (rank == 0) continue;

                if (!matrix.TryGetValue(canonicalEntity, out var rights))
                {
                    rights = new Dictionary<string, (int, string)>(StringComparer.OrdinalIgnoreCase);
                    matrix[canonicalEntity] = rights;
                }
                if (!rights.TryGetValue(right, out var existing) || rank > existing.Rank)
                    rights[right] = (rank, icon);
            }

            return matrix.ToDictionary(
                kvp => kvp.Key,
                kvp => kvp.Value.ToDictionary(r => r.Key, r => r.Value.Icon, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);
        }

        internal static (string Right, string Entity) ParsePrivilegeName(string privilegeName)
        {
            if (string.IsNullOrWhiteSpace(privilegeName)) return (null, null);
            var prefixes = new (string Prefix, string Right)[]
            {
                ("prvCreate", "Create"),
                ("prvRead", "Read"),
                ("prvWrite", "Write"),
                ("prvDelete", "Delete"),
                ("prvAppendTo", "AppendTo"),
                ("prvAppend", "Append"),
                ("prvAssign", "Assign"),
                ("prvShare", "Share")
            };
            foreach (var (prefix, right) in prefixes)
            {
                if (privilegeName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && privilegeName.Length > prefix.Length)
                    return (right, privilegeName.Substring(prefix.Length).ToLowerInvariant());
            }
            return (null, null);
        }

        private static (int Rank, string Icon) MapDepthIcon(int depthMask) => depthMask switch
        {
            8 => (4, "🌐"),
            4 => (3, "🏢"),
            2 => (2, "🏠"),
            1 => (1, "👤"),
            _ => (0, "—")
        };

        // ── 4. CustomApis.md ──────────────────────────────────────────────────────────

        private static void GenerateCustomApis(
            IOrganizationService service,
            string folder,
            IReadOnlyList<string> solutions,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent,
            SolutionDocsSummary summary)
        {
            var apis = FetchSolutionCustomApis(service, solutions);
            summary.CustomApisCount = apis.Count;
            if (apis.Count == 0)
                return;

            var sb = new StringBuilder();
            sb.Append($"# Custom APIs — {SolutionsTitle(solutions)}{NEW_LINE}{NEW_LINE}");
            sb.Append($"> [← Index](README.md) · [Entity Relationship Diagram](Erd.md) · [Global OptionSets](GlobalOptionSet.md){NEW_LINE}{NEW_LINE}");

            sb.Append($"## Overview{NEW_LINE}");
            sb.Append($"<details><summary>Overview ({apis.Count})</summary>{NEW_LINE}{NEW_LINE}");
            sb.Append($"|**#**|**Unique Name**|**Display Name**|**Kind**|**Binding**|**Bound Entity**|**Processing**|**Private**|**Description**|{NEW_LINE}");
            sb.Append($"|:-:|:-|:-|:-|:-|:-|:-|:-:|:-|{NEW_LINE}");
            for (var i = 0; i < apis.Count; i++)
            {
                var api = apis[i];
                var anchor = ToMarkdownAnchor(api.UniqueName);
                var bound = string.IsNullOrWhiteSpace(api.BoundEntity) ? "—" : $"`{api.BoundEntity}`";
                var kind = api.IsFunction ? "Function" : "Action";
                var privIcon = api.IsPrivate ? "✅" : "⬜";
                sb.Append($"|{i + 1}|[`{EscapeCell(api.UniqueName)}`](#{anchor})|{EscapeCell(api.DisplayName)}|`{kind}`|`{api.BindingType}`|{bound}|`{api.AllowedProcessing}`|{privIcon}|{EscapeCell(api.Description)}|{NEW_LINE}");
            }
            sb.Append($"{NEW_LINE}</details>{NEW_LINE}{NEW_LINE}");

            foreach (var api in apis)
            {
                sb.Append($"## {EscapeCell(api.UniqueName)}{NEW_LINE}");
                sb.Append($"<details><summary>{EscapeCell(api.UniqueName)} ({api.RequestParameters.Count} in · {api.ResponseProperties.Count} out)</summary>{NEW_LINE}{NEW_LINE}");
                if (!string.IsNullOrWhiteSpace(api.Description))
                    sb.Append($"> {EscapeCell(api.Description)}{NEW_LINE}{NEW_LINE}");

                if (api.RequestParameters.Count > 0)
                {
                    sb.Append($"### Request Parameters ({api.RequestParameters.Count}){NEW_LINE}");
                    sb.Append($"|**#**|**Unique Name**|**Display Name**|**Type**|**Required**|**Entity**|**Description**|{NEW_LINE}");
                    sb.Append($"|:-:|:-|:-|:-|:-:|:-|:-|{NEW_LINE}");
                    for (var i = 0; i < api.RequestParameters.Count; i++)
                    {
                        var p = api.RequestParameters[i];
                        var reqIcon = p.IsOptional ? "⬜" : "✅";
                        var ent = string.IsNullOrWhiteSpace(p.LogicalEntityName) ? "—" : $"`{p.LogicalEntityName}`";
                        sb.Append($"|{i + 1}|`{EscapeCell(p.UniqueName)}`|{EscapeCell(p.DisplayName)}|`{p.Type}`|{reqIcon}|{ent}|{EscapeCell(p.Description)}|{NEW_LINE}");
                    }
                    sb.Append(NEW_LINE);
                }

                if (api.ResponseProperties.Count > 0)
                {
                    sb.Append($"### Response Properties ({api.ResponseProperties.Count}){NEW_LINE}");
                    sb.Append($"|**#**|**Unique Name**|**Display Name**|**Type**|**Entity**|**Description**|{NEW_LINE}");
                    sb.Append($"|:-:|:-|:-|:-|:-|:-|{NEW_LINE}");
                    for (var i = 0; i < api.ResponseProperties.Count; i++)
                    {
                        var p = api.ResponseProperties[i];
                        var ent = string.IsNullOrWhiteSpace(p.LogicalEntityName) ? "—" : $"`{p.LogicalEntityName}`";
                        sb.Append($"|{i + 1}|`{EscapeCell(p.UniqueName)}`|{EscapeCell(p.DisplayName)}|`{p.Type}`|{ent}|{EscapeCell(p.Description)}|{NEW_LINE}");
                    }
                    sb.Append(NEW_LINE);
                }
                sb.Append($"</details>{NEW_LINE}{NEW_LINE}");
            }

            WriteDocFile(Path.Combine(folder, CustomApisFileName), sb, toolName, compareContent);
            summary.GeneratedFiles.Add(CustomApisFileName);
            SpectreLog.ActionWithLevel1("Generated", CustomApisFileName);
        }

        private static List<CustomApiDocRow> FetchSolutionCustomApis(IOrganizationService service, IReadOnlyList<string> solutions)
        {
            var rows = new List<CustomApiDocRow>();
            try
            {
                var fetchXml = $@"<fetch distinct=""true"">
  <entity name=""customapi"">
    <attribute name=""customapiid"" />
    <attribute name=""uniquename"" />
    <attribute name=""displayname"" />
    <attribute name=""name"" />
    <attribute name=""bindingtype"" />
    <attribute name=""boundentitylogicalname"" />
    <attribute name=""isfunction"" />
    <attribute name=""isprivate"" />
    <attribute name=""allowedcustomprocessingsteptype"" />
    <attribute name=""description"" />
    <order attribute=""uniquename"" />
    <link-entity name=""solutioncomponent"" from=""objectid"" to=""customapiid"" alias=""sc"">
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
                var apiById = new Dictionary<Guid, CustomApiDocRow>();
                foreach (var e in result.Entities)
                {
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("customapiid");
                    if (id != Guid.Empty && !seen.Add(id)) continue;

                    var bindingVal = e.GetAttributeValue<OptionSetValue>("bindingtype")?.Value ?? 0;
                    var procVal = e.GetAttributeValue<OptionSetValue>("allowedcustomprocessingsteptype")?.Value ?? 0;
                    var row = new CustomApiDocRow
                    {
                        Id = id,
                        UniqueName = e.GetAttributeValue<string>("uniquename") ?? e.GetAttributeValue<string>("name") ?? string.Empty,
                        DisplayName = e.GetAttributeValue<string>("displayname") ?? e.GetAttributeValue<string>("name") ?? string.Empty,
                        BindingType = CustomApiBindingTypeMap.TryGetValue(bindingVal, out var bt) ? bt : bindingVal.ToString(),
                        BoundEntity = e.GetAttributeValue<string>("boundentitylogicalname") ?? string.Empty,
                        IsFunction = e.GetAttributeValue<bool?>("isfunction") ?? false,
                        IsPrivate = e.GetAttributeValue<bool?>("isprivate") ?? false,
                        AllowedProcessing = CustomApiProcessingTypeMap.TryGetValue(procVal, out var pt) ? pt : procVal.ToString(),
                        Description = SanitizeDescription(e.GetAttributeValue<string>("description"))
                    };
                    rows.Add(row);
                    if (id != Guid.Empty) apiById[id] = row;
                }

                if (apiById.Count > 0)
                {
                    var valuesXml = string.Join("", apiById.Keys.Select(id => $"<value>{id}</value>"));

                    // Request Parameters
                    var reqFetch = $@"<fetch>
  <entity name=""customapirequestparameter"">
    <attribute name=""customapiid"" />
    <attribute name=""uniquename"" />
    <attribute name=""displayname"" />
    <attribute name=""type"" />
    <attribute name=""isoptional"" />
    <attribute name=""logicalentityname"" />
    <attribute name=""description"" />
    <filter>
      <condition attribute=""customapiid"" operator=""in"">
        {valuesXml}
      </condition>
    </filter>
  </entity>
</fetch>";
                    foreach (var p in service.RetrieveMultiple(new FetchExpression(reqFetch)).Entities)
                    {
                        var apiRef = p.GetAttributeValue<EntityReference>("customapiid");
                        if (apiRef == null || !apiById.TryGetValue(apiRef.Id, out var api)) continue;
                        var typeVal = p.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1;
                        api.RequestParameters.Add(new CustomApiParamRow
                        {
                            UniqueName = p.GetAttributeValue<string>("uniquename") ?? string.Empty,
                            DisplayName = p.GetAttributeValue<string>("displayname") ?? string.Empty,
                            Type = CustomApiParamTypeMap.TryGetValue(typeVal, out var tl) ? tl : typeVal.ToString(),
                            IsOptional = p.GetAttributeValue<bool?>("isoptional") ?? false,
                            LogicalEntityName = p.GetAttributeValue<string>("logicalentityname") ?? string.Empty,
                            Description = SanitizeDescription(p.GetAttributeValue<string>("description"))
                        });
                    }

                    // Response Properties
                    var respFetch = $@"<fetch>
  <entity name=""customapiresponseproperty"">
    <attribute name=""customapiid"" />
    <attribute name=""uniquename"" />
    <attribute name=""displayname"" />
    <attribute name=""type"" />
    <attribute name=""logicalentityname"" />
    <attribute name=""description"" />
    <filter>
      <condition attribute=""customapiid"" operator=""in"">
        {valuesXml}
      </condition>
    </filter>
  </entity>
</fetch>";
                    foreach (var p in service.RetrieveMultiple(new FetchExpression(respFetch)).Entities)
                    {
                        var apiRef = p.GetAttributeValue<EntityReference>("customapiid");
                        if (apiRef == null || !apiById.TryGetValue(apiRef.Id, out var api)) continue;
                        var typeVal = p.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1;
                        api.ResponseProperties.Add(new CustomApiParamRow
                        {
                            UniqueName = p.GetAttributeValue<string>("uniquename") ?? string.Empty,
                            DisplayName = p.GetAttributeValue<string>("displayname") ?? string.Empty,
                            Type = CustomApiParamTypeMap.TryGetValue(typeVal, out var tl) ? tl : typeVal.ToString(),
                            LogicalEntityName = p.GetAttributeValue<string>("logicalentityname") ?? string.Empty,
                            Description = SanitizeDescription(p.GetAttributeValue<string>("description"))
                        });
                    }

                    foreach (var api in rows)
                    {
                        api.RequestParameters.Sort((a, b) => string.Compare(a.UniqueName, b.UniqueName, StringComparison.OrdinalIgnoreCase));
                        api.ResponseProperties.Sort((a, b) => string.Compare(a.UniqueName, b.UniqueName, StringComparison.OrdinalIgnoreCase));
                    }
                }
            }
            catch { /* best-effort custom API fetch */ }
            return rows.OrderBy(r => r.UniqueName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ── Shared helpers ────────────────────────────────────────────────────────────

        private static void WriteDocFile(
            string filePath,
            StringBuilder sb,
            string toolName,
            Func<string, string, (bool Same, string LastLine)> compareContent)
        {
            sb.Append($"{NEW_LINE}---{NEW_LINE}");
            var wikiResult = sb.ToString();
            var (same, _) = compareContent(filePath, wikiResult);
            if (!same)
            {
                wikiResult += $">***This file modified on:*** ";
                wikiResult += $"```{DateTime.Now:yyyy-MMM-dd HH:mm:ss}```";
                File.WriteAllText(filePath, wikiResult, Encoding.UTF8);
            }
        }

        private static string SanitizeDescription(string description)
        {
            if (string.IsNullOrWhiteSpace(description)) return string.Empty;
            var trimmed = description.Trim();
            if (string.Equals(trimmed, "Click to add description", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Click to add description.", StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            return trimmed.Replace("\r\n", " ").Replace("\n", " ");
        }

        private static string EscapeCell(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Replace("|", "\\|").Replace("\r\n", " ").Replace("\n", " ");
        }

        private static string EscapeHtml(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        private static string EscapeXml(string value) => SecurityElement.Escape(value ?? string.Empty) ?? string.Empty;

        private static string ToMarkdownAnchor(string heading)
        {
            if (string.IsNullOrWhiteSpace(heading)) return string.Empty;
            var sb = new StringBuilder();
            foreach (var ch in heading.Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-') sb.Append(ch);
                else if (ch == ' ') sb.Append('-');
            }
            return sb.ToString();
        }

        private sealed class WorkflowDocRow
        {
            public Guid Id { get; set; }
            public string Name { get; set; }
            public int Category { get; set; }
            public string PrimaryEntity { get; set; }
            public string Mode { get; set; }
            public string Scope { get; set; }
            public string Triggers { get; set; }
            public string Status { get; set; }
            public string Description { get; set; }
            public string DslText { get; set; }
            public string ClientData { get; set; }
        }

        private sealed class EnvVarDocRow
        {
            public Guid Id { get; set; }
            public string SchemaName { get; set; }
            public string DisplayName { get; set; }
            public string Type { get; set; }
            public string DefaultValue { get; set; }
            public string CurrentValue { get; set; }
            public string Description { get; set; }
        }

        private sealed class RoleDocRow
        {
            public Guid Id { get; set; }
            public string Name { get; set; }
        }

        private sealed class CustomApiDocRow
        {
            public Guid Id { get; set; }
            public string UniqueName { get; set; }
            public string DisplayName { get; set; }
            public string BindingType { get; set; }
            public string BoundEntity { get; set; }
            public bool IsFunction { get; set; }
            public bool IsPrivate { get; set; }
            public string AllowedProcessing { get; set; }
            public string Description { get; set; }
            public List<CustomApiParamRow> RequestParameters { get; } = new List<CustomApiParamRow>();
            public List<CustomApiParamRow> ResponseProperties { get; } = new List<CustomApiParamRow>();
        }

        private sealed class CustomApiParamRow
        {
            public string UniqueName { get; set; }
            public string DisplayName { get; set; }
            public string Type { get; set; }
            public bool IsOptional { get; set; }
            public string LogicalEntityName { get; set; }
            public string Description { get; set; }
        }
    }
}
