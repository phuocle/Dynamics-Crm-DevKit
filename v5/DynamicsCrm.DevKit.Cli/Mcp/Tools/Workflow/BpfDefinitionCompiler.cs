#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// Deterministically compiles a compact structured BPF definition JSON into synchronized
    /// Dataverse Workflow Runtime Engine XAML and BPF Designer clientdata JSON, resolving step
    /// ClassIds from entity metadata and preserving x:Class, StageIds, and ProcessStepIds across updates.
    /// </summary>
    internal static class BpfDefinitionCompiler
    {
        private static readonly XNamespace NsDefault = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
        private static readonly XNamespace NsMcwb = "clr-namespace:Microsoft.Crm.Workflow.BusinessProcessFlowActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMcwo = "clr-namespace:Microsoft.Crm.Workflow.ObjectModel;assembly=Microsoft.Crm, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMva = "clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMxs = "clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMxswa = "clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsScg = "clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsSco = "clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsSrs = "clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsThis = "clr-namespace:";
        private static readonly XNamespace NsX = "http://schemas.microsoft.com/winfx/2006/xaml";

        private const string WorkflowAssemblySuffix = ", Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private const string StageRelationshipCollectionAqn = "Microsoft.Crm.Workflow.BusinessProcessFlowActivities.StageRelationshipCollectionComposite" + WorkflowAssemblySuffix;
        private const string EntityCompositeAqn = "Microsoft.Crm.Workflow.Activities.EntityComposite" + WorkflowAssemblySuffix;
        private const string StageCompositeAqn = "Microsoft.Crm.Workflow.Activities.StageComposite" + WorkflowAssemblySuffix;
        private const string StepCompositeAqn = "Microsoft.Crm.Workflow.Activities.StepComposite" + WorkflowAssemblySuffix;

        private const string WorkflowStepClass = "WorkflowStep:#Microsoft.Crm.Workflow.ObjectModel";
        private const string RelationshipCollectionStepClass = "RelationshipCollectionStep:#Microsoft.Crm.Workflow.ObjectModel";
        private const string EntityStepClass = "EntityStep:#Microsoft.Crm.Workflow.ObjectModel";
        private const string StageStepClass = "StageStep:#Microsoft.Crm.Workflow.ObjectModel";
        private const string StepStepClass = "StepStep:#Microsoft.Crm.Workflow.ObjectModel";
        private const string ControlStepClass = "ControlStep:#Microsoft.Crm.Workflow.ObjectModel";
        private const string ConditionStepClass = "ConditionStep:#Microsoft.Crm.Workflow.ObjectModel";

        private static readonly Dictionary<string, int> StageCategoryNameToInt = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Qualify"] = 0,
            ["Develop"] = 1,
            ["Propose"] = 2,
            ["Close"] = 3,
            ["Identify"] = 4,
            ["Research"] = 5,
            ["Resolve"] = 6,
            ["Approval"] = 7
        };

        internal sealed record BpfCompileResult(
            bool IsSuccess,
            string? Error,
            string? Xaml,
            string? ClientData,
            string? PrimaryEntity,
            int StageCount,
            int StepCount)
        {
            public static BpfCompileResult Fail(string error) => new(false, error, null, null, null, 0, 0);
            public static BpfCompileResult Ok(string xaml, string clientData, string primaryEntity, int stageCount, int stepCount) =>
                new(true, null, xaml, clientData, primaryEntity, stageCount, stepCount);
        }

        private sealed class ExistingStageInfo
        {
            public string StageId { get; init; } = "";
            public string? StageName { get; init; }
            public List<(string StepId, string? AttributeName)> Steps { get; } = new();
        }

        private sealed class ResolvedStage
        {
            public string StageId { get; init; } = "";
            public string InputStageId { get; init; } = "";
            public string StageName { get; init; } = "";
            public int StageCategory { get; init; } = -1;
            public string PrimaryEntity { get; init; } = "";
            public string? RelationshipName { get; init; }
            public string? RelationshipAttributeName { get; init; }
            public string? NextStageId { get; set; }
            public List<ResolvedStep> Steps { get; } = new();
            public List<ResolvedBranch> Branches { get; } = new();
        }

        private sealed class ResolvedStep
        {
            public string StepId { get; init; } = "";
            public string AttributeName { get; init; } = "";
            public string ControlId { get; init; } = "";
            public string DisplayName { get; init; } = "";
            public string ClassId { get; init; } = "";
            public bool IsRequired { get; init; }
            public bool IsHidden { get; init; }
        }

        private sealed class ResolvedBranch
        {
            public string? BranchLabel { get; init; }
            public string? Condition { get; init; }
            public string? TargetStageId { get; init; }
            public bool IsElse { get; init; }
        }

        internal static BpfCompileResult Compile(
            IOrganizationService orgService,
            string definitionJson,
            string? fallbackEntityName,
            string? existingXaml = null,
            string? existingClientData = null,
            string? workflowTitle = null,
            Guid? workflowEntityId = null,
            string? workflowDescription = null)
        {
            ArgumentNullException.ThrowIfNull(orgService);

            var (graph, parseError) = BpfGraphOperations.ParseDefinitionJson(definitionJson, fallbackEntityName);
            if (parseError != null || graph == null)
                return BpfCompileResult.Fail(parseError ?? "Invalid BPF definition JSON.");

            // Sort stages by explicit Order when provided, preserving relative input order otherwise.
            if (graph.Stages.Any(s => s.Order.HasValue))
            {
                graph.Stages = graph.Stages
                    .Select((s, idx) => (Stage: s, Index: idx))
                    .OrderBy(x => x.Stage.Order ?? int.MaxValue)
                    .ThenBy(x => x.Index)
                    .Select(x => x.Stage)
                    .ToList();
            }

            // Fill stage primary_entity and synthetic stage_id defaults before running graph validation.
            var defaultEntity = graph.PrimaryEntity?.Trim().ToLowerInvariant();
            for (var i = 0; i < graph.Stages.Count; i++)
            {
                var st = graph.Stages[i];
                if (string.IsNullOrWhiteSpace(st.PrimaryEntity) && !string.IsNullOrWhiteSpace(defaultEntity))
                    st.PrimaryEntity = defaultEntity;
                if (string.IsNullOrWhiteSpace(st.StageId))
                    st.StageId = $"stage-{i + 1}";
                if (string.IsNullOrWhiteSpace(st.StageName))
                    st.StageName = $"Stage {i + 1}";
            }

            // Run existing BPF graph validator (unreachable stages, cycles, dangling branches, empty stages, etc.)
            var graphErrors = BpfGraphOperations.ValidateGraphErrors(graph);
            if (graphErrors.Count > 0)
            {
                return BpfCompileResult.Fail(
                    $"BPF definition failed graph validation ({graphErrors.Count} error(s)): {string.Join(" | ", graphErrors)}");
            }

            var primaryEntity = graph.PrimaryEntity!.Trim().ToLowerInvariant();

            // Extract existing x:Class, StageIds, and ProcessStepIds (on update_definition)
            var (existingClassName, existingStages) = ExtractExistingMetadata(existingXaml, existingClientData);
            var workflowClassName = !string.IsNullOrWhiteSpace(existingClassName)
                ? existingClassName!
                : $"XrmWorkflow{Guid.NewGuid():N}";

            // Load attribute metadata for every distinct stage entity and validate all step attributes
            var entityAttributes = new Dictionary<string, Dictionary<string, AttributeMetadata>>(StringComparer.OrdinalIgnoreCase);
            foreach (var stageEntity in graph.Stages.Select(s => s.PrimaryEntity!.Trim().ToLowerInvariant()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var response = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                    {
                        LogicalName = stageEntity,
                        EntityFilters = EntityFilters.Attributes,
                        RetrieveAsIfPublished = true
                    });
                    var attrs = response.EntityMetadata?.Attributes ?? [];
                    entityAttributes[stageEntity] = attrs
                        .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                        .ToDictionary(a => a.LogicalName, a => a, StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception ex)
                {
                    return BpfCompileResult.Fail($"Failed to retrieve metadata for stage entity '{stageEntity}': {ex.Message}");
                }
            }

            // Pass 1: Resolve StageIds (preserving existing StageIds on update) and build symbolic -> GUID map
            var claimedExistingStages = new HashSet<ExistingStageInfo>();
            var stageIdMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var resolvedStages = new List<ResolvedStage>(graph.Stages.Count);

            foreach (var stage in graph.Stages)
            {
                var inputId = stage.StageId!.Trim();
                var stageName = stage.StageName!.Trim();
                var stageEntity = stage.PrimaryEntity!.Trim().ToLowerInvariant();

                ExistingStageInfo? matchedExisting = null;
                string resolvedStageId;
                if (Guid.TryParse(inputId, out var parsedStageGuid) && parsedStageGuid != Guid.Empty)
                {
                    resolvedStageId = parsedStageGuid.ToString("D");
                    matchedExisting = existingStages.FirstOrDefault(e =>
                        !claimedExistingStages.Contains(e) &&
                        string.Equals(e.StageId, resolvedStageId, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    matchedExisting = existingStages.FirstOrDefault(e =>
                        !claimedExistingStages.Contains(e) &&
                        string.Equals(e.StageId, inputId, StringComparison.OrdinalIgnoreCase))
                        ?? existingStages.FirstOrDefault(e =>
                            !claimedExistingStages.Contains(e) &&
                            !string.IsNullOrWhiteSpace(e.StageName) &&
                            string.Equals(e.StageName, stageName, StringComparison.OrdinalIgnoreCase));
                    resolvedStageId = matchedExisting != null
                        ? matchedExisting.StageId
                        : Guid.NewGuid().ToString("D");
                }

                if (matchedExisting != null)
                    claimedExistingStages.Add(matchedExisting);

                stageIdMap[inputId] = resolvedStageId;

                var resolvedStage = new ResolvedStage
                {
                    StageId = resolvedStageId,
                    InputStageId = inputId,
                    StageName = stageName,
                    StageCategory = ParseStageCategory(stage.StageCategory),
                    PrimaryEntity = stageEntity,
                    RelationshipName = string.IsNullOrWhiteSpace(stage.RelationshipName) ? null : stage.RelationshipName.Trim(),
                    RelationshipAttributeName = string.IsNullOrWhiteSpace(stage.RelationshipAttributeName) ? null : stage.RelationshipAttributeName.Trim()
                };

                var attrs = entityAttributes[stageEntity];
                var claimedStepIndices = new HashSet<int>();
                foreach (var step in stage.Steps ?? [])
                {
                    var attrLogical = step.AttributeName!.Trim().ToLowerInvariant();
                    if (!attrs.TryGetValue(attrLogical, out var attrMeta))
                    {
                        return BpfCompileResult.Fail(
                            $"Attribute '{attrLogical}' was not found on table '{stageEntity}' (stage '{stageName}').");
                    }

                    var resolvedStepId = ResolveStepId(step.StepId, attrLogical, matchedExisting, claimedStepIndices);
                    var displayName = !string.IsNullOrWhiteSpace(step.DisplayName)
                        ? step.DisplayName.Trim()
                        : attrMeta.DisplayName?.UserLocalizedLabel?.Label ?? attrMeta.LogicalName;
                    var controlId = !string.IsNullOrWhiteSpace(step.ControlId)
                        ? step.ControlId.Trim()
                        : attrMeta.LogicalName;

                    resolvedStage.Steps.Add(new ResolvedStep
                    {
                        StepId = resolvedStepId,
                        AttributeName = attrMeta.LogicalName,
                        ControlId = controlId,
                        DisplayName = displayName,
                        ClassId = ResolveBpfClassId(attrMeta),
                        IsRequired = step.IsRequired,
                        IsHidden = step.IsHidden
                    });
                }

                resolvedStages.Add(resolvedStage);
            }

            // Pass 2: Resolve NextStageId and Branches using stageIdMap
            var hasAnyExplicitTransition = graph.Stages.Any(s =>
                !string.IsNullOrWhiteSpace(s.NextStageId) ||
                (s.Branches != null && s.Branches.Count > 0));

            for (var i = 0; i < graph.Stages.Count; i++)
            {
                var inputStage = graph.Stages[i];
                var resolved = resolvedStages[i];

                if (inputStage.Branches != null && inputStage.Branches.Count > 0)
                {
                    foreach (var b in inputStage.Branches)
                    {
                        var mappedTarget = !string.IsNullOrWhiteSpace(b.TargetStageId) &&
                                           stageIdMap.TryGetValue(b.TargetStageId.Trim(), out var targetGuid)
                            ? targetGuid
                            : b.TargetStageId?.Trim();
                        resolved.Branches.Add(new ResolvedBranch
                        {
                            BranchLabel = b.BranchLabel,
                            Condition = b.Condition,
                            TargetStageId = mappedTarget,
                            IsElse = b.IsElse
                        });
                    }
                }

                if (!string.IsNullOrWhiteSpace(inputStage.NextStageId))
                {
                    var key = inputStage.NextStageId.Trim();
                    resolved.NextStageId = stageIdMap.TryGetValue(key, out var mapped) ? mapped : key;
                }
                else if (resolved.Branches.Count == 0 && !hasAnyExplicitTransition && i + 1 < resolvedStages.Count)
                {
                    resolved.NextStageId = resolvedStages[i + 1].StageId;
                }
            }

            // Pass 3: Generate Dataverse Workflow Runtime Engine XAML + BPF Designer clientdata
            var title = !string.IsNullOrWhiteSpace(workflowTitle) ? workflowTitle.Trim() : (graph.Name ?? "");
            var (xaml, clientData) = BuildSynchronizedXamlAndClientData(
                workflowClassName,
                primaryEntity,
                title,
                workflowEntityId,
                workflowDescription ?? "",
                resolvedStages);
            var totalSteps = resolvedStages.Sum(s => s.Steps.Count);

            return BpfCompileResult.Ok(xaml, clientData, primaryEntity, resolvedStages.Count, totalSteps);
        }

        internal static string ResolveBpfClassId(AttributeMetadata attribute) => attribute switch
        {
            StringAttributeMetadata s => s.Format?.ToString() switch
            {
                "TextArea" => "E0DECE4B-6FC8-4A8F-A065-082708572369",
                "Email" => "ADA2203E-B4CD-49be-9DDF-234642B43B52",
                "Url" => "71716B6C-711E-476c-8AB8-5D11542BFB47",
                "TickerSymbol" => "1E14AD51-38C1-4251-825B-3E7755635D21",
                _ => "4273EDBD-AC1D-40d3-9FB2-095C621B552D"
            },
            MemoAttributeMetadata => "E0DECE4B-6FC8-4A8F-A065-082708572369",
            LookupAttributeMetadata => "270BD3DB-D9AF-4782-9025-509E298DEC0A",
            MultiSelectPicklistAttributeMetadata => "4AA28AB7-9C13-4F57-A73D-AD894D048B5F",
            PicklistAttributeMetadata => "3EF39988-22BB-4F0B-BBBE-64B5A3748AEE",
            StateAttributeMetadata => "3EF39988-22BB-4F0B-BBBE-64B5A3748AEE",
            StatusAttributeMetadata => "3EF39988-22BB-4F0B-BBBE-64B5A3748AEE",
            DateTimeAttributeMetadata => "5B773807-9FB2-42DB-97C3-7A91EFF8ADFF",
            BooleanAttributeMetadata => "67FAC785-CD58-4F9F-ABB3-4B7DDC6ED5ED",
            IntegerAttributeMetadata i => i.Format switch
            {
                IntegerFormat.Duration => "AA987274-CE4E-4271-A803-66164311A958",
                IntegerFormat.Language => "671A9387-CA5A-4D1E-8AB7-06E39DDCF6B5",
                IntegerFormat.TimeZone => "7C624A0B-F59E-493d-9583-638D34759266",
                _ => "C6D124CA-7EDA-4a60-AEA9-7FB8D318B68F"
            },
            BigIntAttributeMetadata => "C6D124CA-7EDA-4a60-AEA9-7FB8D318B68F",
            DecimalAttributeMetadata => "C3EFE0C3-0EC6-42be-8349-CBD9079DFD8E",
            DoubleAttributeMetadata => "0D2C745A-E5A8-4c8f-BA63-C6D3BB604660",
            MoneyAttributeMetadata => "533B9E00-756B-4312-95A0-DC888637AC78",
            _ => "4273EDBD-AC1D-40d3-9FB2-095C621B552D"
        };

        private static int ParseStageCategory(string? category)
        {
            if (string.IsNullOrWhiteSpace(category))
                return -1;
            var trimmed = category.Trim();
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
                return numeric;
            return StageCategoryNameToInt.TryGetValue(trimmed, out var mapped) ? mapped : -1;
        }

        private static string ResolveStepId(
            string? inputStepId,
            string attributeLogicalName,
            ExistingStageInfo? existingStage,
            HashSet<int> claimedStepIndices)
        {
            if (!string.IsNullOrWhiteSpace(inputStepId) &&
                Guid.TryParse(inputStepId.Trim(), out var parsed) &&
                parsed != Guid.Empty)
            {
                var normalized = parsed.ToString("D");
                if (existingStage != null)
                {
                    for (var i = 0; i < existingStage.Steps.Count; i++)
                    {
                        if (!claimedStepIndices.Contains(i) &&
                            string.Equals(existingStage.Steps[i].StepId, normalized, StringComparison.OrdinalIgnoreCase))
                        {
                            claimedStepIndices.Add(i);
                            break;
                        }
                    }
                }
                return normalized;
            }

            if (existingStage != null)
            {
                if (!string.IsNullOrWhiteSpace(inputStepId))
                {
                    for (var i = 0; i < existingStage.Steps.Count; i++)
                    {
                        if (!claimedStepIndices.Contains(i) &&
                            string.Equals(existingStage.Steps[i].StepId, inputStepId.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            claimedStepIndices.Add(i);
                            return existingStage.Steps[i].StepId;
                        }
                    }
                }

                for (var i = 0; i < existingStage.Steps.Count; i++)
                {
                    if (!claimedStepIndices.Contains(i) &&
                        string.Equals(existingStage.Steps[i].AttributeName, attributeLogicalName, StringComparison.OrdinalIgnoreCase))
                    {
                        claimedStepIndices.Add(i);
                        return existingStage.Steps[i].StepId;
                    }
                }
            }

            return Guid.NewGuid().ToString("D");
        }

        private static (string? ClassName, List<ExistingStageInfo> Stages) ExtractExistingMetadata(
            string? existingXaml,
            string? existingClientData)
        {
            string? className = null;
            var stagesById = new Dictionary<string, ExistingStageInfo>(StringComparer.OrdinalIgnoreCase);
            var stages = new List<ExistingStageInfo>();

            if (!string.IsNullOrWhiteSpace(existingXaml))
            {
                try
                {
                    var doc = XDocument.Parse(existingXaml);
                    className = (string?)doc.Root?.Attribute(NsX + "Class");

                    foreach (var stageRef in doc.Descendants(NsMxswa + "ActivityReference")
                                 .Where(el => ((string?)el.Attribute("AssemblyQualifiedName"))?.Contains("StageComposite", StringComparison.Ordinal) == true))
                    {
                        var props = stageRef.Element(NsMxswa + "ActivityReference.Properties");
                        if (props == null) continue;

                        var stageId = ReadKeyedString(props, "StageId");
                        if (string.IsNullOrWhiteSpace(stageId)) continue;

                        var stageStepLabels = props.Elements(NsSco + "Collection")
                            .FirstOrDefault(c => string.Equals((string?)c.Attribute(NsX + "Key"), "StepLabels", StringComparison.Ordinal));
                        var stageLabel = (stageStepLabels?.Element(NsMcwo + "StepLabel") ?? stageStepLabels?.Element(NsMcwb + "StepLabel"))
                            ?.Attribute("Description")?.Value;
                        if (string.IsNullOrWhiteSpace(stageLabel))
                        {
                            var displayName = (string?)stageRef.Attribute("DisplayName");
                            var colonIdx = displayName?.IndexOf(':') ?? -1;
                            stageLabel = colonIdx >= 0 ? displayName!.Substring(colonIdx + 1).Trim() : displayName;
                        }

                        var info = new ExistingStageInfo { StageId = stageId.Trim(), StageName = stageLabel };
                        foreach (var stepRef in props.Descendants(NsMxswa + "ActivityReference")
                                     .Where(el => ((string?)el.Attribute("AssemblyQualifiedName"))?.Contains("StepComposite", StringComparison.Ordinal) == true))
                        {
                            var stepProps = stepRef.Element(NsMxswa + "ActivityReference.Properties");
                            if (stepProps == null) continue;

                            var processStepId = ReadKeyedString(stepProps, "ProcessStepId");
                            if (string.IsNullOrWhiteSpace(processStepId)) continue;

                            // Support native <mcwb:Control DataFieldName="..." ControlId="..." />
                            var controlEl = stepProps.Descendants(NsMcwb + "Control").FirstOrDefault();
                            var dataFieldName = (string?)controlEl?.Attribute("DataFieldName")
                                ?? (string?)controlEl?.Attribute("ControlId");

                            info.Steps.Add((processStepId.Trim(), dataFieldName?.Trim()));
                        }

                        if (stagesById.TryAdd(info.StageId, info))
                            stages.Add(info);
                    }
                }
                catch
                {
                    // Fall back to clientdata extraction if existing XAML is unparseable
                }
            }

            if (!string.IsNullOrWhiteSpace(existingClientData))
            {
                var parsed = BpfGraphOperations.ParseClientData(existingClientData);
                foreach (var st in parsed.Stages)
                {
                    if (string.IsNullOrWhiteSpace(st.StageId)) continue;
                    if (!stagesById.TryGetValue(st.StageId, out var info))
                    {
                        info = new ExistingStageInfo { StageId = st.StageId.Trim(), StageName = st.StageName };
                        stagesById[info.StageId] = info;
                        stages.Add(info);
                    }

                    foreach (var step in st.Steps ?? [])
                    {
                        if (string.IsNullOrWhiteSpace(step.StepId)) continue;
                        if (!info.Steps.Any(existing => string.Equals(existing.StepId, step.StepId, StringComparison.OrdinalIgnoreCase)))
                            info.Steps.Add((step.StepId.Trim(), step.AttributeName?.Trim()));
                    }
                }
            }

            return (className, stages);
        }

        private static string? ReadKeyedString(XElement propertiesElement, string key) =>
            propertiesElement.Elements()
                .FirstOrDefault(el => string.Equals((string?)el.Attribute(NsX + "Key"), key, StringComparison.Ordinal))
                ?.Value;

        private static (string Xaml, string ClientData) BuildSynchronizedXamlAndClientData(
            string workflowClassName,
            string primaryEntity,
            string workflowTitle,
            Guid? workflowEntityId,
            string workflowDescription,
            List<ResolvedStage> stages)
        {
            var workflowActivities = new List<XElement>();
            var workflowClientSteps = new JsonArray();

            // 1. RelationshipCollectionStep1 (required first child of <mxswa:Workflow>)
            workflowActivities.Add(new XElement(NsMxswa + "ActivityReference",
                new XAttribute("AssemblyQualifiedName", StageRelationshipCollectionAqn),
                new XAttribute("DisplayName", "RelationshipCollectionStep1"),
                new XElement(NsMxswa + "ActivityReference.Properties",
                    new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "Variable"), new XAttribute(NsX + "Key", "Variables")),
                    new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "Activity"), new XAttribute(NsX + "Key", "Activities")))));

            workflowClientSteps.Add(new JsonObject
            {
                ["__class"] = RelationshipCollectionStepClass,
                ["id"] = "RelationshipCollectionStep1",
                ["description"] = "",
                ["name"] = "Step_1",
                ["stepLabels"] = new JsonObject { ["list"] = new JsonArray() },
                ["steps"] = new JsonObject { ["list"] = new JsonArray() }
            });

            // 2. One EntityComposite / EntityStep per stage (matching Dataverse BPF runtime & designer format)
            var stepCounter = 0;
            for (var stageIdx = 0; stageIdx < stages.Count; stageIdx++)
            {
                var stage = stages[stageIdx];
                var stageNumber = stageIdx + 1;
                var entityStepId = $"EntityStep{stageNumber}";
                var stageStepId = $"StageStep{stageNumber}";
                var stageCategoryStr = stage.StageCategory.ToString(CultureInfo.InvariantCulture);

                var stepActivities = new List<XElement>();
                var stepJsonList = new JsonArray();

                foreach (var step in stage.Steps)
                {
                    stepCounter++;
                    var stepStepId = $"StepStep{stepCounter}";
                    var controlStepId = $"ControlStep{stepCounter}";

                    // Dataverse Workflow Runtime Engine requires <Sequence DisplayName="ControlStepN"><mcwb:Control ... /></Sequence>
                    var controlSequence = new XElement(NsDefault + "Sequence",
                        new XAttribute("DisplayName", controlStepId),
                        new XElement(NsMcwb + "Control",
                            new XAttribute("ClassId", step.ClassId),
                            new XAttribute("ControlDisplayName", step.DisplayName),
                            new XAttribute("ControlId", step.ControlId),
                            new XAttribute("DataFieldName", step.AttributeName),
                            new XAttribute("IsSystemControl", "False"),
                            new XAttribute("SystemStepType", "0"),
                            new XElement(NsMcwb + "Control.Parameters",
                                new XElement(NsDefault + "InArgument",
                                    new XAttribute(NsX + "TypeArguments", "x:String"),
                                    new XElement(NsDefault + "Literal",
                                        new XAttribute(NsX + "TypeArguments", "x:String"),
                                        new XAttribute("Value", ""))))));

                    var stepActivity = new XElement(NsMxswa + "ActivityReference",
                        new XAttribute("AssemblyQualifiedName", StepCompositeAqn),
                        new XAttribute("DisplayName", $"{stepStepId}: {step.DisplayName}"),
                        new XElement(NsMxswa + "ActivityReference.Properties",
                            new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "Variable"), new XAttribute(NsX + "Key", "Variables")),
                            new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "Activity"), new XAttribute(NsX + "Key", "Activities"), controlSequence),
                            new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "mcwo:StepLabel"), new XAttribute(NsX + "Key", "StepLabels"),
                                new XElement(NsMcwo + "StepLabel",
                                    new XAttribute("Description", step.DisplayName),
                                    new XAttribute("LabelId", step.StepId),
                                    new XAttribute("LanguageCode", "1033"))),
                            new XElement(NsX + "String", new XAttribute(NsX + "Key", "ProcessStepId"), step.StepId),
                            new XElement(NsX + "Boolean", new XAttribute(NsX + "Key", "IsProcessRequired"), step.IsRequired ? "True" : "False")));

                    stepActivities.Add(stepActivity);

                    var controlJson = new JsonObject
                    {
                        ["__class"] = ControlStepClass,
                        ["id"] = controlStepId,
                        ["description"] = "",
                        ["name"] = $"Step_{stepCounter}",
                        ["stepLabels"] = new JsonObject { ["list"] = new JsonArray() },
                        ["controlId"] = step.ControlId,
                        ["classId"] = step.ClassId,
                        ["dataFieldName"] = step.AttributeName,
                        ["systemStepType"] = "IdentifyContact",
                        ["isSystemControl"] = false,
                        ["parameters"] = "",
                        ["controlDisplayName"] = step.DisplayName,
                        ["isUnbound"] = false,
                        ["controlType"] = "0"
                    };

                    var stepJson = new JsonObject
                    {
                        ["__class"] = StepStepClass,
                        ["id"] = stepStepId,
                        ["description"] = step.DisplayName,
                        ["name"] = $"Step_{stepCounter}",
                        ["stepLabels"] = new JsonObject
                        {
                            ["list"] = new JsonArray(new JsonObject
                            {
                                ["labelId"] = step.StepId,
                                ["languageCode"] = 1033,
                                ["description"] = step.DisplayName
                            })
                        },
                        ["steps"] = new JsonObject { ["list"] = new JsonArray(controlJson) },
                        ["stepStepId"] = step.StepId,
                        ["isProcessRequired"] = step.IsRequired,
                        ["isHidden"] = step.IsHidden
                    };

                    stepJsonList.Add(stepJson);
                }

                var resolvedNextStageId = stage.NextStageId
                    ?? stage.Branches.FirstOrDefault(b => !string.IsNullOrWhiteSpace(b.TargetStageId))?.TargetStageId;

                XElement nextStageElement = !string.IsNullOrWhiteSpace(resolvedNextStageId)
                    ? new XElement(NsX + "String", new XAttribute(NsX + "Key", "NextStageId"), resolvedNextStageId)
                    : new XElement(NsX + "Null", new XAttribute(NsX + "Key", "NextStageId"));

                var stageActivity = new XElement(NsMxswa + "ActivityReference",
                    new XAttribute("AssemblyQualifiedName", StageCompositeAqn),
                    new XAttribute("DisplayName", $"{stageStepId}: {stage.StageName}"),
                    new XElement(NsMxswa + "ActivityReference.Properties",
                        new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "Variable"), new XAttribute(NsX + "Key", "Variables")),
                        new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "Activity"), new XAttribute(NsX + "Key", "Activities"), stepActivities),
                        new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "mcwo:StepLabel"), new XAttribute(NsX + "Key", "StepLabels"),
                            new XElement(NsMcwo + "StepLabel",
                                new XAttribute("Description", stage.StageName),
                                new XAttribute("LabelId", stage.StageId),
                                new XAttribute("LanguageCode", "1033"))),
                        new XElement(NsX + "String", new XAttribute(NsX + "Key", "StageId"), stage.StageId),
                        new XElement(NsX + "String", new XAttribute(NsX + "Key", "StageCategory"), stageCategoryStr),
                        nextStageElement));

                XElement relNameElement = !string.IsNullOrWhiteSpace(stage.RelationshipName)
                    ? new XElement(NsX + "String", new XAttribute(NsX + "Key", "RelationshipName"), stage.RelationshipName)
                    : new XElement(NsX + "Null", new XAttribute(NsX + "Key", "RelationshipName"));

                XElement attrNameElement = !string.IsNullOrWhiteSpace(stage.RelationshipAttributeName)
                    ? new XElement(NsX + "String", new XAttribute(NsX + "Key", "AttributeName"), stage.RelationshipAttributeName)
                    : new XElement(NsX + "Null", new XAttribute(NsX + "Key", "AttributeName"));

                var entityActivity = new XElement(NsMxswa + "ActivityReference",
                    new XAttribute("AssemblyQualifiedName", EntityCompositeAqn),
                    new XAttribute("DisplayName", $"{entityStepId}: {stage.PrimaryEntity}"),
                    new XElement(NsMxswa + "ActivityReference.Properties",
                        new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "Variable"), new XAttribute(NsX + "Key", "Variables")),
                        new XElement(NsSco + "Collection", new XAttribute(NsX + "TypeArguments", "Activity"), new XAttribute(NsX + "Key", "Activities"), stageActivity),
                        relNameElement,
                        attrNameElement,
                        new XElement(NsX + "Boolean", new XAttribute(NsX + "Key", "IsClosedLoop"), "False")));

                workflowActivities.Add(entityActivity);

                var stageJson = new JsonObject
                {
                    ["__class"] = StageStepClass,
                    ["id"] = stageStepId,
                    ["description"] = stage.StageName,
                    ["name"] = $"Step_{stageNumber}",
                    ["stepLabels"] = new JsonObject
                    {
                        ["list"] = new JsonArray(new JsonObject
                        {
                            ["labelId"] = stage.StageId,
                            ["languageCode"] = 1033,
                            ["description"] = stage.StageName
                        })
                    },
                    ["steps"] = new JsonObject { ["list"] = stepJsonList },
                    ["stageId"] = stage.StageId,
                    ["nextStageId"] = stage.NextStageId,
                    ["stageCategory"] = stageCategoryStr
                };

                var entityStepChildren = new JsonArray(stageJson);
                if (stage.Branches.Count > 0)
                {
                    foreach (var branch in stage.Branches)
                    {
                        stepCounter++;
                        entityStepChildren.Add(new JsonObject
                        {
                            ["__class"] = ConditionStepClass,
                            ["id"] = $"ConditionStep{stepCounter}",
                            ["description"] = branch.BranchLabel ?? (branch.IsElse ? "Else" : "Condition"),
                            ["condition"] = branch.Condition ?? (branch.IsElse ? "Else" : ""),
                            ["targetStageId"] = branch.TargetStageId,
                            ["isElse"] = branch.IsElse
                        });
                    }
                }

                workflowClientSteps.Add(new JsonObject
                {
                    ["__class"] = EntityStepClass,
                    ["id"] = entityStepId,
                    ["description"] = stage.PrimaryEntity,
                    ["name"] = $"Step_{stageNumber}",
                    ["stepLabels"] = new JsonObject { ["list"] = new JsonArray() },
                    ["steps"] = new JsonObject { ["list"] = entityStepChildren },
                    ["relationshipName"] = stage.RelationshipName,
                    ["attributeName"] = stage.RelationshipAttributeName,
                    ["isClosedLoop"] = false
                });
            }

            var nextStepIndex = Math.Max(stages.Count, stepCounter) + 1;
            var rootClientData = new JsonObject
            {
                ["__class"] = WorkflowStepClass,
                ["id"] = "WorkflowStep0",
                ["description"] = workflowDescription,
                ["name"] = "Step_0",
                ["stepLabels"] = new JsonObject { ["list"] = new JsonArray() },
                ["steps"] = new JsonObject { ["list"] = workflowClientSteps },
                ["primaryEntityName"] = primaryEntity,
                ["nextStepIndex"] = nextStepIndex.ToString(CultureInfo.InvariantCulture),
                ["isCrmUIWorkflow"] = true,
                ["category"] = "4",
                ["businessProcessType"] = "0",
                ["mode"] = "0",
                ["title"] = workflowTitle,
                ["workflowEntityId"] = workflowEntityId?.ToString("D"),
                ["formId"] = null,
                ["argumentsArray"] = new JsonArray(),
                ["variables"] = new JsonArray(),
                ["inputs"] = new JsonArray()
            };

            var activityRoot = new XElement(NsDefault + "Activity",
                new XAttribute(NsX + "Class", workflowClassName),
                new XAttribute("xmlns", NsDefault.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "mcwb", NsMcwb.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "mcwo", NsMcwo.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "mva", NsMva.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "mxs", NsMxs.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "mxswa", NsMxswa.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "scg", NsScg.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "sco", NsSco.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "srs", NsSrs.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "this", NsThis.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "x", NsX.NamespaceName),
                new XElement(NsX + "Members",
                    new XElement(NsX + "Property", new XAttribute("Name", "InputEntities"), new XAttribute("Type", "InArgument(scg:IDictionary(x:String, mxs:Entity))")),
                    new XElement(NsX + "Property", new XAttribute("Name", "CreatedEntities"), new XAttribute("Type", "InArgument(scg:IDictionary(x:String, mxs:Entity))"))),
                new XElement(NsThis + $"{workflowClassName}.InputEntities",
                    new XElement(NsDefault + "InArgument", new XAttribute(NsX + "TypeArguments", "scg:IDictionary(x:String, mxs:Entity)"))),
                new XElement(NsThis + $"{workflowClassName}.CreatedEntities",
                    new XElement(NsDefault + "InArgument", new XAttribute(NsX + "TypeArguments", "scg:IDictionary(x:String, mxs:Entity)"))),
                new XElement(NsMva + "VisualBasic.Settings", "Assembly references and imported namespaces for internal implementation"),
                new XElement(NsMxswa + "Workflow", workflowActivities));

            var xamlString = "<?xml version=\"1.0\" encoding=\"utf-16\"?>\n" + activityRoot.ToString(SaveOptions.None);
            var clientDataString = rootClientData.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

            return (xamlString, clientDataString);
        }
    }
}
