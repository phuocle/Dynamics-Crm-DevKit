#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// Read-only Business Process Flow (workflow category=4) graph builder, validator,
    /// clientdata parser, security-role reader, and platform-limit guards for DEVKIT-BPF-001:
    /// - L387.1: validate BPF graph (live or JSON definition) + block direct clientdata stage mutations (0 writes).
    /// - L387.2: parse stage steps (fields + required), branches (conditions + targets), and BPF security roles.
    /// - L387.3: block undo after BPF delete even with a JSON backup_path (0 writes).
    /// </summary>
    internal static class BpfGraphOperations
    {
        private const int BpfCategory = 4;
        private const int ActiveWorkflowState = 1;
        private const int ActiveBpfInstanceState = 0;

        private static readonly string[] BpfPrivilegePrefixes =
        [
            "prvCreate",
            "prvRead",
            "prvWrite",
            "prvDelete",
            "prvAppend",
            "prvAppendTo"
        ];

        private static readonly Regex LogicalNamePattern = new(@"^[a-z][a-z0-9_]*$", RegexOptions.Compiled);

        private static readonly Dictionary<int, string> StageCategoryMap = new()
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

        private static readonly Dictionary<int, string> ConditionOperatorIntMap = new()
        {
            [0] = "==",
            [1] = "!=",
            [2] = ">",
            [3] = "<",
            [4] = ">=",
            [5] = "<=",
            [6] = "CONTAINS",
            [7] = "NOT CONTAINS",
            [8] = "BEGINS WITH",
            [9] = "NOT BEGINS WITH",
            [10] = "ENDS WITH",
            [11] = "NOT ENDS WITH",
            [12] = "IS NULL",
            [13] = "IS NOT NULL"
        };

        private static readonly Dictionary<string, string> ConditionOperatorNameMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Equal"] = "==",
            ["Eq"] = "==",
            ["NotEqual"] = "!=",
            ["Ne"] = "!=",
            ["GreaterThan"] = ">",
            ["Gt"] = ">",
            ["GreaterEqual"] = ">=",
            ["Ge"] = ">=",
            ["LessThan"] = "<",
            ["Lt"] = "<",
            ["LessEqual"] = "<=",
            ["Le"] = "<=",
            ["Null"] = "IS NULL",
            ["IsNull"] = "IS NULL",
            ["NotNull"] = "IS NOT NULL",
            ["IsNotNull"] = "IS NOT NULL",
            ["Like"] = "CONTAINS",
            ["Contains"] = "CONTAINS",
            ["NotLike"] = "NOT CONTAINS",
            ["NotContains"] = "NOT CONTAINS",
            ["BeginsWith"] = "BEGINS WITH",
            ["EndsWith"] = "ENDS WITH",
            ["In"] = "IN",
            ["NotIn"] = "NOT IN"
        };

        public static readonly string[] ValidatePayloadKeys =
        [
            "definition",
            "definition_json",
            "check_active_instances"
        ];

        public static readonly string[] UndoPayloadKeys =
        [
            "backup_path"
        ];

        public static readonly string[] BlockedMutationActions =
        [
            "create",
            "update",
            "create_stage",
            "update_stage",
            "delete_stage",
            "patch_clientdata"
        ];

        internal static bool IsBlockedMutationAction(string? action)
        {
            if (string.IsNullOrWhiteSpace(action)) return false;
            var normalized = action.Trim().ToLowerInvariant();
            return BlockedMutationActions.Contains(normalized, StringComparer.OrdinalIgnoreCase);
        }

        internal static Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? id,
            string? name,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(conn);
            ArgumentNullException.ThrowIfNull(payload);

            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            if (normalizedAction == "validate")
            {
                return Task.FromResult(Validate(conn, id, entityName, payload, cancellationToken));
            }

            if (normalizedAction == "undo")
            {
                return Task.FromResult(BlockUndo(payload.GetNullableString("backup_path")));
            }

            if (IsBlockedMutationAction(normalizedAction))
            {
                return Task.FromResult(BlockDirectStageMutation(normalizedAction, id, name, entityName));
            }

            return Task.FromResult(McpToolResults.Error(
                $"Unsupported BPF action '{action?.Trim() ?? ""}'.",
                "Valid BPF actions: 'validate', 'activate', 'deactivate', 'delete'. Direct stage authoring via clientdata and undo after delete are blocked by Dataverse platform limits."));
        }

        // ─────────────────────────────────────────────────────────────────────
        // L387.1 — Read-only BPF graph construction & validation (0 writes)
        // ─────────────────────────────────────────────────────────────────────

        internal static CallToolResult Validate(
            ConnectionBundle conn,
            string? id,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(conn);
            ArgumentNullException.ThrowIfNull(payload);
            cancellationToken.ThrowIfCancellationRequested();

            var definitionJson = ExtractDefinitionJson(payload);
            var hasId = !string.IsNullOrWhiteSpace(id);
            var hasDefinition = !string.IsNullOrWhiteSpace(definitionJson);

            if (!hasId && !hasDefinition)
            {
                return McpToolResults.Error(
                    "BPF 'validate' requires either top-level id (live BPF workflowid) or payload.definition / payload.definition_json.",
                    "Pass id='<workflowid>' to validate an existing BPF in Dataverse, or pass payload.definition with stages, steps, branches, and primary_entity.");
            }

            if (hasId && hasDefinition)
            {
                return McpToolResults.Error(
                    "Cannot combine top-level id with payload.definition / payload.definition_json on BPF 'validate'.",
                    "Pass either id for live BPF validation OR payload.definition for offline definition validation.");
            }

            var checkActiveInstances = payload.GetBool("check_active_instances", true);

            if (hasId)
            {
                if (!Guid.TryParse(id!.Trim(), out var bpfGuid) || bpfGuid == Guid.Empty)
                {
                    return McpToolResults.Error(
                        $"'{id.Trim()}' is not a valid BPF workflow GUID.",
                        "Use inspect_automation(resource='bpfs') to find the BPF workflowid.");
                }

                return ValidateLiveBpf(conn.OrgService, bpfGuid, entityName, checkActiveInstances, cancellationToken);
            }

            return ValidateDefinitionJson(definitionJson!, entityName);
        }

        private static CallToolResult ValidateLiveBpf(
            IOrganizationService orgService,
            Guid bpfId,
            string? expectedEntityName,
            bool checkActiveInstances,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var bpfIdStr = bpfId.ToString("D");
            var workflowFetch = $@"<fetch top='1'>
  <entity name='workflow'>
    <attribute name='workflowid'/>
    <attribute name='name'/>
    <attribute name='uniquename'/>
    <attribute name='primaryentity'/>
    <attribute name='statecode'/>
    <attribute name='statuscode'/>
    <attribute name='ismanaged'/>
    <attribute name='businessprocesstype'/>
    <attribute name='clientdata'/>
    <filter>
      <condition attribute='workflowid' operator='eq' value='{EscapeXml(bpfIdStr)}'/>
      <condition attribute='category' operator='eq' value='{BpfCategory}'/>
    </filter>
  </entity>
</fetch>";

            var wfResult = orgService.RetrieveMultiple(new FetchExpression(workflowFetch));
            if (wfResult.Entities.Count == 0)
            {
                return McpToolResults.Error(
                    $"Business Process Flow '{bpfIdStr}' not found (or not a BPF workflow with category={BpfCategory}).",
                    "Use inspect_automation(resource='bpfs') to list available BPFs.");
            }

            var wf = wfResult.Entities[0];
            var name = wf.GetAttributeValue<string>("name") ?? bpfIdStr;
            var uniqueName = NullIfEmpty(wf.GetAttributeValue<string>("uniquename"));
            var primaryEntity = NullIfEmpty(wf.GetAttributeValue<string>("primaryentity"));
            var stateValue = wf.GetAttributeValue<OptionSetValue>("statecode")?.Value;
            var status = stateValue == ActiveWorkflowState ? "Active" : "Draft";
            var clientData = wf.GetAttributeValue<string>("clientdata");

            var stageFetch = $@"<fetch>
  <entity name='processstage'>
    <attribute name='processstageid'/>
    <attribute name='stagename'/>
    <attribute name='stagecategory'/>
    <attribute name='primaryentitytypecode'/>
    <filter>
      <condition attribute='processid' operator='eq' value='{EscapeXml(bpfIdStr)}'/>
    </filter>
  </entity>
</fetch>";

            var stageEntities = orgService.RetrieveMultiple(new FetchExpression(stageFetch)).Entities;
            var parsedClientData = ParseClientData(clientData);
            var issues = new List<BpfValidationIssue>();

            if (!string.IsNullOrWhiteSpace(expectedEntityName) &&
                !string.IsNullOrWhiteSpace(primaryEntity) &&
                !string.Equals(expectedEntityName.Trim(), primaryEntity, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new BpfValidationIssue
                {
                    Severity = "error",
                    Code = "primary_entity_mismatch",
                    Message = $"BPF primary entity is '{primaryEntity}', which does not match expected entity_name '{expectedEntityName.Trim()}'."
                });
            }

            var parsedById = new Dictionary<string, BpfGraphStageInput>(StringComparer.OrdinalIgnoreCase);
            foreach (var ps in parsedClientData.Stages)
            {
                if (!string.IsNullOrWhiteSpace(ps.StageId))
                    parsedById.TryAdd(ps.StageId, ps);
            }

            var processStageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stages = new List<BpfGraphStageInput>();

            // Build stages from processstage records enriched with clientdata steps/branches/nextStageId
            foreach (var e in stageEntities)
            {
                var sid = e.Id.ToString("D");
                processStageIds.Add(sid);
                parsedById.TryGetValue(sid, out var parsed);
                var categoryValue = e.GetAttributeValue<OptionSetValue>("stagecategory")?.Value;
                var categoryLabel = categoryValue.HasValue && StageCategoryMap.TryGetValue(categoryValue.Value, out var mapped)
                    ? mapped
                    : categoryValue.HasValue ? $"Custom ({categoryValue.Value})" : parsed?.StageCategory;

                stages.Add(new BpfGraphStageInput
                {
                    StageId = sid,
                    StageName = NullIfEmpty(e.GetAttributeValue<string>("stagename")) ?? parsed?.StageName,
                    StageCategory = categoryLabel,
                    PrimaryEntity = NullIfEmpty(e.GetAttributeValue<string>("primaryentitytypecode")) ?? parsed?.PrimaryEntity,
                    NextStageId = parsed?.NextStageId,
                    Order = parsed?.Order,
                    Steps = parsed?.Steps ?? new List<BpfStageStepEntry>(),
                    Branches = parsed?.Branches ?? new List<BpfStageBranchEntry>()
                });
            }

            // Order stages according to clientdata visual sequence
            if (parsedClientData.StageOrder.Count > 0)
            {
                var orderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < parsedClientData.StageOrder.Count; i++)
                    orderMap.TryAdd(parsedClientData.StageOrder[i], i);

                stages = stages
                    .OrderBy(s => orderMap.TryGetValue(s.StageId ?? "", out var idx) ? idx : int.MaxValue)
                    .ThenBy(s => s.StageName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                // Detect clientdata stages missing from processstage table
                foreach (var cdStage in parsedClientData.Stages)
                {
                    if (!string.IsNullOrWhiteSpace(cdStage.StageId) && !processStageIds.Contains(cdStage.StageId))
                    {
                        issues.Add(new BpfValidationIssue
                        {
                            Severity = "error",
                            Code = "clientdata_orphan_stage",
                            StageId = cdStage.StageId,
                            StageName = cdStage.StageName,
                            Message = $"Stage '{cdStage.StageName ?? cdStage.StageId}' exists in workflow.clientdata but has no matching processstage record."
                        });
                    }
                }

                // Detect processstage records missing from clientdata order
                foreach (var s in stages)
                {
                    if (!string.IsNullOrWhiteSpace(s.StageId) && !orderMap.ContainsKey(s.StageId))
                    {
                        issues.Add(new BpfValidationIssue
                        {
                            Severity = "warning",
                            Code = "processstage_unlisted_in_clientdata",
                            StageId = s.StageId,
                            StageName = s.StageName,
                            Message = $"processstage '{s.StageName ?? s.StageId}' is not listed in workflow.clientdata visual stage order."
                        });
                    }
                }
            }

            // Check active instances impact on backing BPF entity (read-only)
            int? activeInstanceCount = null;
            if (checkActiveInstances)
            {
                if (!string.IsNullOrWhiteSpace(uniqueName))
                {
                    activeInstanceCount = TryCountActiveBpfInstances(orgService, uniqueName);
                }

                if (activeInstanceCount.HasValue && activeInstanceCount.Value > 0)
                {
                    issues.Add(new BpfValidationIssue
                    {
                        Severity = "warning",
                        Code = "active_instances_impact",
                        Message = $"BPF '{name}' (backing table '{uniqueName}') has {activeInstanceCount.Value} active running instance(s). Changing stages, branches, or deleting this BPF can disrupt traversedpath, activestageid, and in-flight instances."
                    });
                }
                else if (stateValue == ActiveWorkflowState)
                {
                    issues.Add(new BpfValidationIssue
                    {
                        Severity = "warning",
                        Code = "active_bpf_impact",
                        Message = $"BPF '{name}' is currently Active. Structural modifications must be authored in Power Apps BPF Designer and transported via Solution ZIP after assessing running instances."
                    });
                }
            }

            var graphInput = new BpfGraphInput
            {
                Mode = "live",
                WorkflowId = bpfIdStr,
                Name = name,
                UniqueName = uniqueName,
                PrimaryEntity = primaryEntity,
                Status = status,
                EntryStageId = stages.FirstOrDefault()?.StageId,
                ActiveInstanceCount = activeInstanceCount,
                Stages = stages
            };

            return BuildValidationResult(graphInput, issues);
        }

        private static CallToolResult ValidateDefinitionJson(string definitionJson, string? fallbackEntityName)
        {
            var (graphInput, parseError) = ParseDefinitionJson(definitionJson, fallbackEntityName);
            if (parseError != null || graphInput == null)
            {
                return McpToolResults.Error(
                    parseError ?? "Invalid BPF definition JSON.",
                    "Pass a valid JSON object containing primary_entity (or primaryEntity) and stages[].");
            }

            return BuildValidationResult(graphInput, new List<BpfValidationIssue>());
        }

        internal static (BpfGraphInput? Graph, string? Error) ParseDefinitionJson(string definitionJson, string? fallbackEntityName)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(definitionJson);
            }
            catch (JsonException ex)
            {
                return (null, $"Invalid BPF definition JSON: {ex.Message}");
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return (null, "BPF definition must be a JSON object.");

                BpfGraphInput graphInput;
                if (IsDataverseClientDataTree(root))
                {
                    var parsed = ParseClientDataElement(root);
                    graphInput = new BpfGraphInput
                    {
                        Mode = "definition",
                        Name = GetStringProp(root, "name", "description") ?? "BPF Definition",
                        UniqueName = GetStringProp(root, "unique_name", "uniqueName"),
                        PrimaryEntity = GetStringProp(root, "primary_entity", "primaryEntity", "entityName") ?? NullIfEmpty(fallbackEntityName),
                        EntryStageId = GetStringProp(root, "entry_stage_id", "entryStageId", "start_stage_id", "startStageId")
                            ?? parsed.Stages.FirstOrDefault()?.StageId,
                        Stages = parsed.Stages
                    };
                }
                else
                {
                    graphInput = ParseDefinitionGraphObject(root, fallbackEntityName);
                }

                return (graphInput, null);
            }
        }

        internal static List<string> ValidateGraphErrors(BpfGraphInput input)
        {
            var result = BuildValidationResult(input, new List<BpfValidationIssue>());
            var errors = new List<string>();
            if (result.StructuredContent.HasValue &&
                result.StructuredContent.Value.TryGetProperty("issues", out var issuesEl) &&
                issuesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var issue in issuesEl.EnumerateArray())
                {
                    var severity = issue.TryGetProperty("severity", out var sev) ? sev.GetString() : null;
                    if (string.Equals(severity, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        var msg = issue.TryGetProperty("message", out var m) ? m.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(msg))
                            errors.Add(msg);
                    }
                }
            }
            return errors;
        }

        private static CallToolResult BuildValidationResult(BpfGraphInput input, List<BpfValidationIssue> initialIssues)
        {
            var issues = new List<BpfValidationIssue>(initialIssues);

            // 1. Validate primary entity
            if (string.IsNullOrWhiteSpace(input.PrimaryEntity) ||
                string.Equals(input.PrimaryEntity.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new BpfValidationIssue
                {
                    Severity = "error",
                    Code = "missing_primary_entity",
                    Message = "BPF is missing a valid primary entity (primaryentity cannot be empty or 'none')."
                });
            }
            else if (!LogicalNamePattern.IsMatch(input.PrimaryEntity.Trim()))
            {
                issues.Add(new BpfValidationIssue
                {
                    Severity = "error",
                    Code = "invalid_primary_entity",
                    Message = $"BPF primary entity '{input.PrimaryEntity.Trim()}' is not a valid Dataverse logical table name."
                });
            }

            // 2. Validate stageCount == 0
            if (input.Stages.Count == 0)
            {
                issues.Add(new BpfValidationIssue
                {
                    Severity = "error",
                    Code = "empty_stages",
                    Message = "BPF has 0 stages (stageCount == 0). At least one stage is required."
                });
            }

            // 3. Validate stage IDs, duplicates, order conflicts, stage entities, and step fields
            var stageById = new Dictionary<string, BpfGraphStageInput>(StringComparer.OrdinalIgnoreCase);
            var seenOrders = new HashSet<int>();

            for (var i = 0; i < input.Stages.Count; i++)
            {
                var stage = input.Stages[i];
                var sid = stage.StageId?.Trim();
                var sname = stage.StageName ?? sid ?? $"Stage[{i}]";

                if (string.IsNullOrWhiteSpace(sid))
                {
                    issues.Add(new BpfValidationIssue
                    {
                        Severity = "error",
                        Code = "missing_stage_id",
                        StageName = sname,
                        Message = $"Stage '{sname}' at index {i} is missing stageId."
                    });
                }
                else if (!stageById.TryAdd(sid, stage))
                {
                    issues.Add(new BpfValidationIssue
                    {
                        Severity = "error",
                        Code = "duplicate_stage_id",
                        StageId = sid,
                        StageName = sname,
                        Message = $"Duplicate stageId '{sid}' detected on stage '{sname}'."
                    });
                }

                if (stage.Order.HasValue)
                {
                    if (stage.Order.Value < 0)
                    {
                        issues.Add(new BpfValidationIssue
                        {
                            Severity = "error",
                            Code = "conflicting_stage_order",
                            StageId = sid,
                            StageName = sname,
                            Message = $"Stage '{sname}' has negative order ({stage.Order.Value})."
                        });
                    }
                    else if (!seenOrders.Add(stage.Order.Value))
                    {
                        issues.Add(new BpfValidationIssue
                        {
                            Severity = "error",
                            Code = "conflicting_stage_order",
                            StageId = sid,
                            StageName = sname,
                            Message = $"Stage '{sname}' has conflicting duplicate order value ({stage.Order.Value})."
                        });
                    }
                }

                var stageEntity = stage.PrimaryEntity?.Trim();
                if (string.IsNullOrWhiteSpace(stageEntity) ||
                    string.Equals(stageEntity, "none", StringComparison.OrdinalIgnoreCase) ||
                    !LogicalNamePattern.IsMatch(stageEntity))
                {
                    issues.Add(new BpfValidationIssue
                    {
                        Severity = "error",
                        Code = "invalid_stage_entity",
                        StageId = sid,
                        StageName = sname,
                        Message = $"Stage '{sname}' references missing or invalid entity '{stageEntity ?? "(null)"}'."
                    });
                }

                if (stage.Steps != null)
                {
                    for (var sIdx = 0; sIdx < stage.Steps.Count; sIdx++)
                    {
                        var step = stage.Steps[sIdx];
                        if (string.IsNullOrWhiteSpace(step.AttributeName))
                        {
                            var reqLabel = step.IsRequired ? "Required step" : "Step";
                            issues.Add(new BpfValidationIssue
                            {
                                Severity = "error",
                                Code = "missing_step_field",
                                StageId = sid,
                                StageName = sname,
                                Message = $"{reqLabel} '{step.DisplayName ?? step.StepId ?? $"#{sIdx + 1}"}' in stage '{sname}' is missing attributeName (bound field)."
                            });
                        }
                    }
                }
            }

            // 4. Build directed edges and validate branches & nextStageId
            var edges = new List<BpfGraphEdge>();
            var adjacency = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var sid in stageById.Keys)
                adjacency[sid] = new List<string>();

            var hasAnyExplicitTransition = input.Stages.Any(s =>
                !string.IsNullOrWhiteSpace(s.NextStageId) ||
                (s.Branches != null && s.Branches.Count > 0));

            for (var i = 0; i < input.Stages.Count; i++)
            {
                var stage = input.Stages[i];
                var fromId = stage.StageId?.Trim();
                if (string.IsNullOrWhiteSpace(fromId)) continue;
                var fromName = stage.StageName ?? fromId;

                if (stage.Branches != null && stage.Branches.Count > 0)
                {
                    foreach (var branch in stage.Branches)
                    {
                        if (!branch.IsElse && string.IsNullOrWhiteSpace(branch.Condition))
                        {
                            issues.Add(new BpfValidationIssue
                            {
                                Severity = "error",
                                Code = "empty_branch_condition",
                                StageId = fromId,
                                StageName = fromName,
                                Message = $"Branch '{branch.BranchLabel ?? branch.TargetStageId ?? "(unnamed)"}' from stage '{fromName}' has an empty condition."
                            });
                        }

                        var targetId = branch.TargetStageId?.Trim();
                        var targetExists = !string.IsNullOrWhiteSpace(targetId) && stageById.ContainsKey(targetId);
                        if (!targetExists)
                        {
                            issues.Add(new BpfValidationIssue
                            {
                                Severity = "error",
                                Code = "dangling_branch_target",
                                StageId = fromId,
                                StageName = fromName,
                                Message = $"Branch '{branch.BranchLabel ?? branch.Condition ?? "(unnamed)"}' from stage '{fromName}' points to non-existent targetStageId '{targetId ?? "(empty)"}'."
                            });
                        }
                        else
                        {
                            adjacency[fromId].Add(targetId!);
                        }

                        edges.Add(new BpfGraphEdge
                        {
                            FromStageId = fromId,
                            ToStageId = targetId ?? "",
                            Kind = "branch",
                            BranchLabel = branch.BranchLabel,
                            Condition = branch.Condition,
                            IsElse = branch.IsElse,
                            TargetExists = targetExists
                        });
                    }
                }

                if (!string.IsNullOrWhiteSpace(stage.NextStageId))
                {
                    var nextId = stage.NextStageId.Trim();
                    var targetExists = stageById.ContainsKey(nextId);
                    if (!targetExists)
                    {
                        issues.Add(new BpfValidationIssue
                        {
                            Severity = "error",
                            Code = "dangling_next_stage",
                            StageId = fromId,
                            StageName = fromName,
                            Message = $"Stage '{fromName}' nextStageId points to non-existent stage '{nextId}'."
                        });
                    }
                    else
                    {
                        adjacency[fromId].Add(nextId);
                    }

                    edges.Add(new BpfGraphEdge
                    {
                        FromStageId = fromId,
                        ToStageId = nextId,
                        Kind = "next",
                        TargetExists = targetExists
                    });
                }
                else if (!hasAnyExplicitTransition && i + 1 < input.Stages.Count)
                {
                    // Purely linear definition without explicit nextStageId/branches: connect sequential stages
                    var nextStage = input.Stages[i + 1];
                    var nextId = nextStage.StageId?.Trim();
                    if (!string.IsNullOrWhiteSpace(nextId) && stageById.ContainsKey(nextId))
                    {
                        adjacency[fromId].Add(nextId);
                        edges.Add(new BpfGraphEdge
                        {
                            FromStageId = fromId,
                            ToStageId = nextId,
                            Kind = "next",
                            TargetExists = true
                        });
                    }
                }
            }

            // 5. Reachability BFS from entry stage
            var entryStageId = !string.IsNullOrWhiteSpace(input.EntryStageId)
                ? input.EntryStageId.Trim()
                : input.Stages.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.StageId))?.StageId?.Trim();

            var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(entryStageId))
            {
                if (!stageById.ContainsKey(entryStageId))
                {
                    issues.Add(new BpfValidationIssue
                    {
                        Severity = "error",
                        Code = "invalid_entry_stage",
                        StageId = entryStageId,
                        Message = $"Entry stage '{entryStageId}' does not exist in the BPF stage list."
                    });
                }
                else
                {
                    var queue = new Queue<string>();
                    reachable.Add(entryStageId);
                    queue.Enqueue(entryStageId);
                    while (queue.Count > 0)
                    {
                        var current = queue.Dequeue();
                        if (!adjacency.TryGetValue(current, out var neighbors)) continue;
                        foreach (var neighbor in neighbors)
                        {
                            if (reachable.Add(neighbor))
                                queue.Enqueue(neighbor);
                        }
                    }
                }
            }

            foreach (var stage in input.Stages)
            {
                var sid = stage.StageId?.Trim();
                if (string.IsNullOrWhiteSpace(sid) || !stageById.ContainsKey(sid)) continue;
                if (!reachable.Contains(sid))
                {
                    issues.Add(new BpfValidationIssue
                    {
                        Severity = "error",
                        Code = "unreachable_stage",
                        StageId = sid,
                        StageName = stage.StageName ?? sid,
                        Message = $"Stage '{stage.StageName ?? sid}' ({sid}) is unreachable from entry stage '{entryStageId ?? "(none)"}'."
                    });
                }
            }

            // 6. Cycle detection via 3-color DFS
            var color = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 0=white, 1=gray, 2=black
            var stack = new List<string>();
            var reportedCycles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cycleCount = 0;

            void Dfs(string node)
            {
                color[node] = 1;
                stack.Add(node);

                if (adjacency.TryGetValue(node, out var neighbors))
                {
                    foreach (var next in neighbors)
                    {
                        var nextColor = color.TryGetValue(next, out var c) ? c : 0;
                        if (nextColor == 1)
                        {
                            var idx = stack.FindIndex(x => string.Equals(x, next, StringComparison.OrdinalIgnoreCase));
                            var cycleNodes = idx >= 0 ? stack.Skip(idx).Append(next).ToList() : new List<string> { node, next };
                            var cycleKey = string.Join(" -> ", cycleNodes);
                            if (reportedCycles.Add(cycleKey))
                            {
                                cycleCount++;
                                stageById.TryGetValue(node, out var stageInfo);
                                issues.Add(new BpfValidationIssue
                                {
                                    Severity = "error",
                                    Code = "cycle_detected",
                                    StageId = node,
                                    StageName = stageInfo?.StageName ?? node,
                                    Message = $"Cycle detected in BPF stage graph: {cycleKey}."
                                });
                            }
                        }
                        else if (nextColor == 0)
                        {
                            Dfs(next);
                        }
                    }
                }

                stack.RemoveAt(stack.Count - 1);
                color[node] = 2;
            }

            foreach (var sid in stageById.Keys)
            {
                if (!color.TryGetValue(sid, out var c) || c == 0)
                    Dfs(sid);
            }

            // 7. Build normalized graph nodes for output
            var nodes = input.Stages.Select(s =>
            {
                var sid = s.StageId?.Trim() ?? "";
                var steps = s.Steps ?? new List<BpfStageStepEntry>();
                return new BpfGraphNode
                {
                    StageId = sid,
                    StageName = s.StageName,
                    StageCategory = s.StageCategory,
                    PrimaryEntity = s.PrimaryEntity,
                    Order = s.Order,
                    StepCount = steps.Count,
                    RequiredStepCount = steps.Count(st => st.IsRequired),
                    Steps = steps,
                    IsEntryStage = !string.IsNullOrWhiteSpace(entryStageId) &&
                        string.Equals(sid, entryStageId, StringComparison.OrdinalIgnoreCase),
                    IsReachable = reachable.Contains(sid)
                };
            }).ToList();

            var errorCount = issues.Count(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase));
            var warningCount = issues.Count(i => string.Equals(i.Severity, "warning", StringComparison.OrdinalIgnoreCase));
            var valid = errorCount == 0;
            var unreachableCount = nodes.Count(n => !n.IsReachable);

            var summary = valid
                ? $"BPF '{input.Name ?? "(unnamed)"}' graph valid: {nodes.Count} stage(s), {edges.Count} edge(s), {warningCount} warning(s)."
                : $"BPF '{input.Name ?? "(unnamed)"}' graph invalid: {errorCount} error(s), {warningCount} warning(s) across {nodes.Count} stage(s).";

            return McpToolResults.Success(
                summary,
                new
                {
                    resource = "bpf",
                    action = "validate",
                    mode = input.Mode,
                    valid,
                    workflowId = input.WorkflowId,
                    name = input.Name,
                    uniqueName = input.UniqueName,
                    primaryEntity = input.PrimaryEntity,
                    status = input.Status,
                    stageCount = nodes.Count,
                    edgeCount = edges.Count,
                    reachableStageCount = nodes.Count - unreachableCount,
                    unreachableStageCount = unreachableCount,
                    cycleCount,
                    activeInstanceCount = input.ActiveInstanceCount,
                    errorCount,
                    warningCount,
                    issues,
                    graph = new
                    {
                        entryStageId,
                        nodes,
                        edges
                    },
                    platformNote = "Read-only graph validation only (0 writes). Dataverse blocks direct stage/step mutation via processstage.clientdata (UpdateProcessStages is private); author stages in Power Apps BPF Designer and transport via Solution ZIP."
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // L387.1 — Block direct stage/step mutation via clientdata (0 writes)
        // ─────────────────────────────────────────────────────────────────────

        internal static CallToolResult BlockDirectStageMutation(
            string action,
            string? id = null,
            string? name = null,
            string? entityName = null)
        {
            var normalizedAction = string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();
            return McpToolResults.Error(
                $"BPF '{normalizedAction}' (direct stage/step authoring via processstage.clientdata) is blocked by Dataverse platform limits.",
                "processstage.clientdata is read-only and UpdateProcessStages is a private Dataverse message. Author BPF stages, steps, and branches in Power Apps BPF Designer and deploy via Solution ZIP. Use manage_logic(resource='bpf', action='validate') for read-only graph validation.",
                new
                {
                    resource = "bpf",
                    action = normalizedAction,
                    status = "blocked_platform_limit",
                    reason = "processstage_clientdata_readonly_and_UpdateProcessStages_private",
                    writeCount = 0,
                    id,
                    name,
                    entityName
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // L387.3 — Block undo after BPF delete (0 writes, even with backup_path)
        // ─────────────────────────────────────────────────────────────────────

        internal static CallToolResult BlockUndo(string? backupPath = null)
        {
            return McpToolResults.Error(
                "Undo is blocked for Business Process Flows (resource='bpf'), even when a JSON backup_path is provided.",
                "A BPF workflow definition and its auto-created backing instance table (traversedpath, activestageid, stage IDs, and running instances) have separate lifecycles, and RestoreComponentVersion is private in Dataverse. Re-import the Solution ZIP containing the BPF definition (or recreate it in Power Apps BPF Designer using the JSON backup as reference only).",
                new
                {
                    resource = "bpf",
                    action = "undo",
                    status = "blocked_undo_not_supported",
                    reason = "backing_entity_lifecycle_and_RestoreComponentVersion_private",
                    backupPath = NullIfEmpty(backupPath),
                    writeCount = 0
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // L387.2 — Shared clientdata parser (steps + branches + stage order)
        // ─────────────────────────────────────────────────────────────────────

        internal static BpfParsedClientData ParseClientData(string? clientData)
        {
            var result = new BpfParsedClientData();
            if (string.IsNullOrWhiteSpace(clientData))
                return result;

            try
            {
                using var doc = JsonDocument.Parse(clientData);
                return ParseClientDataElement(doc.RootElement);
            }
            catch (JsonException)
            {
                return result;
            }
        }

        private static BpfParsedClientData ParseClientDataElement(JsonElement root)
        {
            var result = new BpfParsedClientData();
            var stagesById = new Dictionary<string, BpfGraphStageInput>(StringComparer.OrdinalIgnoreCase);

            WalkClientDataNode(root, null, result, stagesById);

            // Resolve branch targetStageName across all parsed stages
            foreach (var stage in result.Stages)
            {
                foreach (var branch in stage.Branches)
                {
                    if (string.IsNullOrWhiteSpace(branch.TargetStageName) &&
                        !string.IsNullOrWhiteSpace(branch.TargetStageId) &&
                        stagesById.TryGetValue(branch.TargetStageId, out var target))
                    {
                        branch.TargetStageName = target.StageName;
                    }
                }
            }

            return result;
        }

        private static BpfGraphStageInput? WalkClientDataNode(
            JsonElement element,
            BpfGraphStageInput? precedingStage,
            BpfParsedClientData result,
            Dictionary<string, BpfGraphStageInput> stagesById)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return precedingStage;

            var className = GetClassName(element);
            if (IsClass(className, "StageStep"))
            {
                return ParseStageStepElement(element, precedingStage, result, stagesById);
            }

            if (IsClass(className, "ConditionStep") || IsClass(className, "ConditionBranchStep") || IsClass(className, "BranchStep"))
            {
                ProcessConditionElement(element, precedingStage, isElseContext: false, result, stagesById);
                return precedingStage;
            }

            if (TryGetStepsList(element, out var listEl))
            {
                return WalkStepList(listEl, precedingStage, result, stagesById);
            }

            return precedingStage;
        }

        private static BpfGraphStageInput? WalkStepList(
            JsonElement listElement,
            BpfGraphStageInput? precedingStage,
            BpfParsedClientData result,
            Dictionary<string, BpfGraphStageInput> stagesById)
        {
            var currentStage = precedingStage;
            foreach (var child in listElement.EnumerateArray())
            {
                if (child.ValueKind != JsonValueKind.Object) continue;
                var className = GetClassName(child);

                if (IsClass(className, "StageStep"))
                {
                    var parsedStage = ParseStageStepElement(child, currentStage, result, stagesById);
                    currentStage = parsedStage;
                }
                else if (IsClass(className, "ConditionStep") || IsClass(className, "ConditionBranchStep") || IsClass(className, "BranchStep"))
                {
                    ProcessConditionElement(child, currentStage, isElseContext: false, result, stagesById);
                }
                else if (TryGetStepsList(child, out var nestedList))
                {
                    currentStage = WalkStepList(nestedList, currentStage, result, stagesById);
                }
            }

            return currentStage;
        }

        private static BpfGraphStageInput ParseStageStepElement(
            JsonElement element,
            BpfGraphStageInput? precedingStage,
            BpfParsedClientData result,
            Dictionary<string, BpfGraphStageInput> stagesById)
        {
            var stageId = GetStringProp(element, "stageId", "stage_id", "id") ?? "";
            var stageName = GetStringProp(element, "stageName", "stage_name", "description", "name");
            var primaryEntity = GetStringProp(element, "entityName", "primaryEntity", "primary_entity", "primaryEntityLogicalName");
            var nextStageId = GetStringProp(element, "nextStageId", "next_stage_id");
            var order = GetNullableIntProp(element, "order", "sequence");
            string? stageCategory = null;
            var categoryInt = GetNullableIntProp(element, "stageCategory", "stage_category");
            if (categoryInt.HasValue)
            {
                stageCategory = StageCategoryMap.TryGetValue(categoryInt.Value, out var label)
                    ? label
                    : $"Custom ({categoryInt.Value})";
            }
            else
            {
                stageCategory = GetStringProp(element, "stageCategory", "stage_category");
            }

            var stage = new BpfGraphStageInput
            {
                StageId = stageId,
                StageName = stageName,
                PrimaryEntity = primaryEntity,
                StageCategory = stageCategory,
                NextStageId = nextStageId,
                Order = order,
                Steps = new List<BpfStageStepEntry>(),
                Branches = new List<BpfStageBranchEntry>()
            };

            if (!string.IsNullOrWhiteSpace(stageId))
            {
                result.StageOrder.Add(stageId);
                stagesById.TryAdd(stageId, stage);
            }
            result.Stages.Add(stage);

            // Connect linear transition from preceding sibling StageStep if it had no explicit branch/nextStageId
            if (precedingStage != null &&
                !string.IsNullOrWhiteSpace(stageId) &&
                precedingStage.Branches.Count == 0 &&
                string.IsNullOrWhiteSpace(precedingStage.NextStageId))
            {
                precedingStage.NextStageId = stageId;
            }

            // Parse inline branches array on the StageStep if present
            if (TryGetPropertyIgnoreCase(element, "branches", out var branchesEl) && branchesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in branchesEl.EnumerateArray())
                {
                    if (b.ValueKind != JsonValueKind.Object) continue;
                    stage.Branches.Add(ParseSimpleBranchObject(b));
                }
            }

            // Parse nested steps.list (StepStep / ControlStep / nested ConditionStep)
            if (TryGetStepsList(element, out var listEl))
            {
                foreach (var child in listEl.EnumerateArray())
                {
                    if (child.ValueKind != JsonValueKind.Object) continue;
                    var childClass = GetClassName(child);
                    if (IsClass(childClass, "StepStep") || IsClass(childClass, "ControlStep"))
                    {
                        ExtractStepsFromElement(child, stage.Steps);
                    }
                    else if (IsClass(childClass, "ConditionStep") || IsClass(childClass, "ConditionBranchStep") || IsClass(childClass, "BranchStep"))
                    {
                        ProcessConditionElement(child, stage, isElseContext: false, result, stagesById);
                    }
                    else if (IsClass(childClass, "StageStep"))
                    {
                        ParseStageStepElement(child, stage, result, stagesById);
                    }
                    else if (HasAnyProperty(child, "attributeName", "attribute_name", "dataFieldName", "field"))
                    {
                        stage.Steps.Add(ParseSimpleStepObject(child));
                    }
                }
            }

            return stage;
        }

        private static void ExtractStepsFromElement(JsonElement element, List<BpfStageStepEntry> targetSteps)
        {
            var className = GetClassName(element);
            if (IsClass(className, "ControlStep"))
            {
                targetSteps.Add(new BpfStageStepEntry
                {
                    StepId = GetStringProp(element, "stepId", "step_id", "id"),
                    AttributeName = GetStringProp(element, "dataFieldName", "attributeName", "attribute_name", "field"),
                    DisplayName = GetStringProp(element, "controlDisplayName", "displayName", "display_name", "description", "name"),
                    IsRequired = GetBoolProp(element, "isProcessRequired", "isRequired", "is_required", "required"),
                    ControlId = GetStringProp(element, "controlId", "control_id")
                });
                return;
            }

            // StepStep: often wraps one or more ControlStep items in steps.list
            var parentStepId = GetStringProp(element, "stepStepId", "stepId", "step_id", "id");
            var parentDisplay = GetStringProp(element, "description", "displayName", "display_name", "name");
            var parentRequired = GetBoolProp(element, "isProcessRequired", "isRequired", "is_required", "required");

            var foundControl = false;
            if (TryGetStepsList(element, out var nestedList))
            {
                foreach (var child in nestedList.EnumerateArray())
                {
                    if (child.ValueKind != JsonValueKind.Object) continue;
                    var childClass = GetClassName(child);
                    if (IsClass(childClass, "ControlStep") || HasAnyProperty(child, "dataFieldName", "attributeName", "attribute_name", "field"))
                    {
                        foundControl = true;
                        targetSteps.Add(new BpfStageStepEntry
                        {
                            StepId = GetStringProp(child, "stepId", "step_id", "id") ?? parentStepId,
                            AttributeName = GetStringProp(child, "dataFieldName", "attributeName", "attribute_name", "field"),
                            DisplayName = GetStringProp(child, "controlDisplayName", "displayName", "display_name", "description", "name") ?? parentDisplay,
                            IsRequired = GetBoolProp(child, "isProcessRequired", "isRequired", "is_required", "required") || parentRequired,
                            ControlId = GetStringProp(child, "controlId", "control_id")
                        });
                    }
                }
            }

            if (!foundControl)
            {
                targetSteps.Add(new BpfStageStepEntry
                {
                    StepId = parentStepId,
                    AttributeName = GetStringProp(element, "dataFieldName", "attributeName", "attribute_name", "field"),
                    DisplayName = parentDisplay,
                    IsRequired = parentRequired,
                    ControlId = GetStringProp(element, "controlId", "control_id")
                });
            }
        }

        private static void ProcessConditionElement(
            JsonElement conditionEl,
            BpfGraphStageInput? sourceStage,
            bool isElseContext,
            BpfParsedClientData result,
            Dictionary<string, BpfGraphStageInput> stagesById)
        {
            var branchLabel = GetStringProp(conditionEl, "branchLabel", "branch_label", "description", "name", "label");
            var conditionText = ExtractConditionExpression(conditionEl);
            var explicitTargetId = GetStringProp(conditionEl, "targetStageId", "target_stage_id", "nextStageId", "next_stage_id");
            var explicitIsElse = GetBoolProp(conditionEl, "isElse", "is_else") || (isElseContext && string.IsNullOrWhiteSpace(conditionText));

            // If this is a ConditionBranchStep container that only holds child ConditionSteps in steps.list
            if (string.IsNullOrWhiteSpace(conditionText) &&
                string.IsNullOrWhiteSpace(explicitTargetId) &&
                !HasAnyProperty(conditionEl, "thenSteps", "elseSteps", "otherwiseSteps", "elseBranch") &&
                TryGetStepsList(conditionEl, out var containerList))
            {
                var hasChildConditions = containerList.EnumerateArray()
                    .Any(c => c.ValueKind == JsonValueKind.Object &&
                              (IsClass(GetClassName(c), "ConditionStep") || IsClass(GetClassName(c), "BranchStep")));
                if (hasChildConditions)
                {
                    foreach (var child in containerList.EnumerateArray())
                    {
                        if (child.ValueKind == JsonValueKind.Object)
                            ProcessConditionElement(child, sourceStage, isElseContext: false, result, stagesById);
                    }
                    return;
                }
            }

            // 1. THEN branch target
            string? thenTargetStageId = explicitTargetId;
            string? thenTargetStageName = GetStringProp(conditionEl, "targetStageName", "target_stage_name");

            if (TryGetChildList(conditionEl, "thenSteps", out var thenList) ||
                TryGetStepsList(conditionEl, out thenList))
            {
                var beforeCount = result.Stages.Count;
                WalkStepList(thenList, precedingStage: null, result, stagesById);
                if (string.IsNullOrWhiteSpace(thenTargetStageId) && result.Stages.Count > beforeCount)
                {
                    var firstThenStage = result.Stages[beforeCount];
                    thenTargetStageId = firstThenStage.StageId;
                    thenTargetStageName ??= firstThenStage.StageName;
                }
            }

            if (sourceStage != null && (!string.IsNullOrWhiteSpace(thenTargetStageId) || !string.IsNullOrWhiteSpace(conditionText)))
            {
                sourceStage.Branches.Add(new BpfStageBranchEntry
                {
                    BranchLabel = branchLabel,
                    Condition = string.IsNullOrWhiteSpace(conditionText) && explicitIsElse ? "Else" : conditionText,
                    TargetStageId = thenTargetStageId,
                    TargetStageName = thenTargetStageName,
                    IsElse = explicitIsElse
                });
            }

            // 2. ELSE / OTHERWISE branch target (may be another ConditionStep for else-if, or a StageStep for else)
            var explicitElseTargetId = GetStringProp(conditionEl, "elseTargetStageId", "else_target_stage_id");
            if (!string.IsNullOrWhiteSpace(explicitElseTargetId) && sourceStage != null)
            {
                sourceStage.Branches.Add(new BpfStageBranchEntry
                {
                    BranchLabel = GetStringProp(conditionEl, "elseBranchLabel", "else_branch_label") ?? "Else",
                    Condition = "Else",
                    TargetStageId = explicitElseTargetId,
                    IsElse = true
                });
            }

            if (TryGetChildList(conditionEl, "elseSteps", out var elseList) ||
                TryGetChildList(conditionEl, "otherwiseSteps", out elseList) ||
                TryGetChildList(conditionEl, "elseBranch", out elseList))
            {
                var elseItems = elseList.EnumerateArray().ToList();
                var handledAsCondition = false;
                foreach (var item in elseItems)
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var itemClass = GetClassName(item);
                    if (IsClass(itemClass, "ConditionStep") || IsClass(itemClass, "ConditionBranchStep") || IsClass(itemClass, "BranchStep"))
                    {
                        handledAsCondition = true;
                        ProcessConditionElement(item, sourceStage, isElseContext: true, result, stagesById);
                    }
                }

                if (!handledAsCondition)
                {
                    var beforeCount = result.Stages.Count;
                    WalkStepList(elseList, precedingStage: null, result, stagesById);
                    if (sourceStage != null && result.Stages.Count > beforeCount)
                    {
                        var firstElseStage = result.Stages[beforeCount];
                        sourceStage.Branches.Add(new BpfStageBranchEntry
                        {
                            BranchLabel = GetStringProp(conditionEl, "elseBranchLabel", "else_branch_label") ?? "Else",
                            Condition = "Else",
                            TargetStageId = firstElseStage.StageId,
                            TargetStageName = firstElseStage.StageName,
                            IsElse = true
                        });
                    }
                }
            }
            else if (TryGetPropertyIgnoreCase(conditionEl, "elseBranch", out var elseObj) && elseObj.ValueKind == JsonValueKind.Object)
            {
                var elseClass = GetClassName(elseObj);
                if (IsClass(elseClass, "ConditionStep") || IsClass(elseClass, "BranchStep"))
                {
                    ProcessConditionElement(elseObj, sourceStage, isElseContext: true, result, stagesById);
                }
                else if (IsClass(elseClass, "StageStep"))
                {
                    var elseStage = ParseStageStepElement(elseObj, precedingStage: null, result, stagesById);
                    if (sourceStage != null)
                    {
                        sourceStage.Branches.Add(new BpfStageBranchEntry
                        {
                            BranchLabel = "Else",
                            Condition = "Else",
                            TargetStageId = elseStage.StageId,
                            TargetStageName = elseStage.StageName,
                            IsElse = true
                        });
                    }
                }
            }
        }

        private static string? ExtractConditionExpression(JsonElement conditionEl)
        {
            if (TryGetPropertyIgnoreCase(conditionEl, "conditionExpression", out var exprEl) ||
                TryGetPropertyIgnoreCase(conditionEl, "condition", out exprEl) ||
                TryGetPropertyIgnoreCase(conditionEl, "expression", out exprEl))
            {
                return FormatConditionElement(exprEl);
            }
            return null;
        }

        private static string? FormatConditionElement(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.String)
                return NullIfEmpty(el.GetString());

            if (el.ValueKind != JsonValueKind.Object)
                return null;

            // Compound conditions: logicalOperator + conditions (array or { list: [...] })
            if (TryGetPropertyIgnoreCase(el, "conditions", out var condsEl))
            {
                JsonElement? condArray = null;
                if (condsEl.ValueKind == JsonValueKind.Array)
                    condArray = condsEl;
                else if (condsEl.ValueKind == JsonValueKind.Object &&
                         TryGetPropertyIgnoreCase(condsEl, "list", out var listEl) &&
                         listEl.ValueKind == JsonValueKind.Array)
                    condArray = listEl;

                if (condArray.HasValue)
                {
                    var parts = new List<string>();
                    foreach (var item in condArray.Value.EnumerateArray())
                    {
                        var formatted = FormatConditionElement(item);
                        if (!string.IsNullOrWhiteSpace(formatted))
                            parts.Add(formatted);
                    }
                    if (parts.Count > 0)
                    {
                        var logical = GetStringProp(el, "logicalOperator", "logical_operator", "operator") ?? "AND";
                        var op = logical.Trim().Equals("or", StringComparison.OrdinalIgnoreCase) || logical.Trim() == "1"
                            ? " OR "
                            : " AND ";
                        return string.Join(op, parts);
                    }
                }
            }

            var attr = GetStringProp(el, "attributeName", "attribute_name", "field", "leftOperand", "column");
            var opStr = FormatConditionOperator(el);
            var val = FormatConditionValue(el);

            if (!string.IsNullOrWhiteSpace(attr))
            {
                if (opStr is "IS NULL" or "IS NOT NULL")
                    return $"{attr} {opStr}";
                if (!string.IsNullOrWhiteSpace(opStr) && val != null)
                    return $"{attr} {opStr} {val}";
                if (!string.IsNullOrWhiteSpace(opStr))
                    return $"{attr} {opStr}";
                return attr;
            }

            return NullIfEmpty(el.GetRawText());
        }

        private static string? FormatConditionOperator(JsonElement el)
        {
            if (!TryGetPropertyIgnoreCase(el, "conditionOperator", out var opEl) &&
                !TryGetPropertyIgnoreCase(el, "operator", out opEl))
                return null;

            if (opEl.ValueKind == JsonValueKind.Number && opEl.TryGetInt32(out var opInt))
                return ConditionOperatorIntMap.TryGetValue(opInt, out var mapped) ? mapped : opInt.ToString(CultureInfo.InvariantCulture);

            if (opEl.ValueKind == JsonValueKind.String)
            {
                var raw = opEl.GetString()?.Trim();
                if (string.IsNullOrEmpty(raw)) return null;
                return ConditionOperatorNameMap.TryGetValue(raw, out var mapped) ? mapped : raw;
            }

            return null;
        }

        private static string? FormatConditionValue(JsonElement el)
        {
            if (!TryGetPropertyIgnoreCase(el, "value", out var valEl) &&
                !TryGetPropertyIgnoreCase(el, "rightOperand", out valEl) &&
                !TryGetPropertyIgnoreCase(el, "values", out valEl))
                return null;

            return valEl.ValueKind switch
            {
                JsonValueKind.String => $"'{valEl.GetString()}'",
                JsonValueKind.Number => valEl.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Array => "[" + string.Join(", ", valEl.EnumerateArray().Select(v => v.ToString())) + "]",
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => valEl.GetRawText()
            };
        }

        // ─────────────────────────────────────────────────────────────────────
        // L387.2 — Security roles reader for BPF backing entity (0 writes)
        // ─────────────────────────────────────────────────────────────────────

        internal static List<BpfSecurityRoleEntry>? QuerySecurityRoles(IOrganizationService orgService, string? uniqueName)
        {
            if (orgService == null || string.IsNullOrWhiteSpace(uniqueName))
                return null;

            var batch = QuerySecurityRolesBatch(orgService, [uniqueName]);
            return batch.TryGetValue(uniqueName.Trim(), out var roles) ? roles : null;
        }

        internal static Dictionary<string, List<BpfSecurityRoleEntry>> QuerySecurityRolesBatch(
            IOrganizationService orgService,
            IEnumerable<string?> uniqueNames)
        {
            var results = new Dictionary<string, List<BpfSecurityRoleEntry>>(StringComparer.OrdinalIgnoreCase);
            if (orgService == null) return results;

            var normalizedNames = uniqueNames
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (normalizedNames.Count == 0) return results;

            var conditions = new StringBuilder();
            foreach (var name in normalizedNames)
            {
                foreach (var prefix in BpfPrivilegePrefixes)
                    conditions.AppendLine($"            <condition attribute='name' operator='eq' value='{EscapeXml(prefix + name)}'/>");
            }

            var fetchXml = $@"<fetch distinct='true'>
  <entity name='role'>
    <attribute name='roleid'/>
    <attribute name='name'/>
    <attribute name='businessunitid'/>
    <attribute name='ismanaged'/>
    <link-entity name='roleprivileges' from='roleid' to='roleid' alias='rp'>
      <link-entity name='privilege' from='privilegeid' to='privilegeid' alias='p'>
        <attribute name='name'/>
        <filter type='or'>
{conditions}        </filter>
      </link-entity>
    </link-entity>
    <order attribute='name'/>
  </entity>
</fetch>";

            try
            {
                var response = orgService.RetrieveMultiple(new FetchExpression(fetchXml));
                foreach (var name in normalizedNames)
                    results[name] = new List<BpfSecurityRoleEntry>();

                // Map: uniqueName -> roleId -> BpfSecurityRoleEntry
                var grouped = new Dictionary<string, Dictionary<string, BpfSecurityRoleEntry>>(StringComparer.OrdinalIgnoreCase);
                foreach (var name in normalizedNames)
                    grouped[name] = new Dictionary<string, BpfSecurityRoleEntry>(StringComparer.OrdinalIgnoreCase);

                foreach (var row in response.Entities)
                {
                    var roleId = row.Id.ToString("D");
                    var roleName = row.GetAttributeValue<string>("name") ?? "";
                    var businessUnit = row.GetAttributeValue<EntityReference>("businessunitid")?.Name;
                    var isManaged = row.GetAttributeValue<bool?>("ismanaged");
                    var privName = row.GetAttributeValue<AliasedValue>("p.name")?.Value?.ToString();

                    var matchedTargets = MatchPrivilegeToUniqueNames(privName, normalizedNames);
                    if (matchedTargets.Count == 0 && normalizedNames.Count == 1)
                    {
                        matchedTargets.Add((normalizedNames[0], NormalizePrivilegeVerb(privName, normalizedNames[0])));
                    }

                    foreach (var (targetUniqueName, verb) in matchedTargets)
                    {
                        var byRole = grouped[targetUniqueName];
                        if (!byRole.TryGetValue(roleId, out var entry))
                        {
                            entry = new BpfSecurityRoleEntry
                            {
                                RoleId = roleId,
                                Name = roleName,
                                BusinessUnit = NullIfEmpty(businessUnit),
                                IsManaged = isManaged,
                                Privileges = new List<string>()
                            };
                            byRole[roleId] = entry;
                        }

                        if (!string.IsNullOrWhiteSpace(verb) &&
                            !entry.Privileges.Contains(verb, StringComparer.OrdinalIgnoreCase))
                        {
                            entry.Privileges.Add(verb);
                        }
                    }
                }

                foreach (var name in normalizedNames)
                {
                    var list = grouped[name].Values
                        .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    foreach (var role in list)
                    {
                        if (role.Privileges == null || role.Privileges.Count == 0)
                            role.Privileges = null;
                        else
                            role.Privileges.Sort(StringComparer.OrdinalIgnoreCase);
                    }
                    results[name] = list;
                }
            }
            catch
            {
                // Gracefully respect missing role/privilege read permissions without failing BPF inspection.
                results.Clear();
            }

            return results;
        }

        private static List<(string UniqueName, string? Verb)> MatchPrivilegeToUniqueNames(
            string? privilegeName,
            List<string> uniqueNames)
        {
            var matches = new List<(string, string?)>();
            if (string.IsNullOrWhiteSpace(privilegeName)) return matches;

            foreach (var uniqueName in uniqueNames)
            {
                foreach (var prefix in BpfPrivilegePrefixes)
                {
                    if (string.Equals(privilegeName, prefix + uniqueName, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add((uniqueName, prefix.Substring(3))); // strip "prv"
                        break;
                    }
                }
            }

            return matches;
        }

        private static string? NormalizePrivilegeVerb(string? privilegeName, string uniqueName)
        {
            if (string.IsNullOrWhiteSpace(privilegeName)) return null;
            foreach (var prefix in BpfPrivilegePrefixes)
            {
                if (string.Equals(privilegeName, prefix + uniqueName, StringComparison.OrdinalIgnoreCase))
                    return prefix.Substring(3);
            }
            return privilegeName.Trim();
        }

        private static int? TryCountActiveBpfInstances(IOrganizationService orgService, string backingEntityLogicalName)
        {
            if (!LogicalNamePattern.IsMatch(backingEntityLogicalName))
                return null;

            var fetchXml = $@"<fetch aggregate='true'>
  <entity name='{EscapeXml(backingEntityLogicalName)}'>
    <attribute name='businessprocessflowinstanceid' alias='activeCount' aggregate='count'/>
    <filter>
      <condition attribute='statecode' operator='eq' value='{ActiveBpfInstanceState}'/>
    </filter>
  </entity>
</fetch>";

            try
            {
                var result = orgService.RetrieveMultiple(new FetchExpression(fetchXml));
                var first = result.Entities.FirstOrDefault();
                var countVal = first?.GetAttributeValue<AliasedValue>("activeCount")?.Value;
                if (countVal is int count) return count;
                if (countVal != null && int.TryParse(countVal.ToString(), out var parsed)) return parsed;
                return 0;
            }
            catch
            {
                // Backing entity may not exist yet (Draft BPF) or caller lacks read privilege.
                return null;
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Definition JSON parser (simplified graph schema)
        // ─────────────────────────────────────────────────────────────────────

        private static BpfGraphInput ParseDefinitionGraphObject(JsonElement root, string? fallbackEntityName)
        {
            var stages = new List<BpfGraphStageInput>();
            if (TryGetPropertyIgnoreCase(root, "stages", out var stagesEl) && stagesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var sEl in stagesEl.EnumerateArray())
                {
                    if (sEl.ValueKind != JsonValueKind.Object) continue;
                    var stage = new BpfGraphStageInput
                    {
                        StageId = GetStringProp(sEl, "stage_id", "stageId", "id") ?? "",
                        StageName = GetStringProp(sEl, "stage_name", "stageName", "name"),
                        StageCategory = GetStringProp(sEl, "stage_category", "stageCategory", "category"),
                        PrimaryEntity = GetStringProp(sEl, "primary_entity", "primaryEntity", "entity", "entity_name", "entityName"),
                        RelationshipName = GetStringProp(sEl, "relationship_name", "relationshipName"),
                        RelationshipAttributeName = GetStringProp(sEl, "relationship_attribute", "relationshipAttribute", "lookup_attribute", "lookupAttribute"),
                        NextStageId = GetStringProp(sEl, "next_stage_id", "nextStageId"),
                        Order = GetNullableIntProp(sEl, "order", "sequence"),
                        Steps = new List<BpfStageStepEntry>(),
                        Branches = new List<BpfStageBranchEntry>()
                    };

                    if (TryGetPropertyIgnoreCase(sEl, "steps", out var stepsEl) && stepsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var stEl in stepsEl.EnumerateArray())
                        {
                            if (stEl.ValueKind == JsonValueKind.Object)
                                stage.Steps.Add(ParseSimpleStepObject(stEl));
                        }
                    }

                    if (TryGetPropertyIgnoreCase(sEl, "branches", out var branchesEl) && branchesEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var bEl in branchesEl.EnumerateArray())
                        {
                            if (bEl.ValueKind == JsonValueKind.Object)
                                stage.Branches.Add(ParseSimpleBranchObject(bEl));
                        }
                    }

                    stages.Add(stage);
                }
            }

            return new BpfGraphInput
            {
                Mode = "definition",
                Name = GetStringProp(root, "name", "display_name", "displayName") ?? "BPF Definition",
                UniqueName = GetStringProp(root, "unique_name", "uniqueName"),
                PrimaryEntity = GetStringProp(root, "primary_entity", "primaryEntity", "entity", "entity_name", "entityName")
                    ?? NullIfEmpty(fallbackEntityName),
                EntryStageId = GetStringProp(root, "entry_stage_id", "entryStageId", "start_stage_id", "startStageId"),
                Stages = stages
            };
        }

        private static BpfStageStepEntry ParseSimpleStepObject(JsonElement el) => new()
        {
            StepId = GetStringProp(el, "step_id", "stepId", "process_step_id", "processStepId", "id"),
            AttributeName = GetStringProp(el, "attribute_name", "attributeName", "dataFieldName", "field"),
            DisplayName = GetStringProp(el, "display_name", "displayName", "controlDisplayName", "name", "label"),
            IsRequired = GetBoolProp(el, "is_required", "isRequired", "isProcessRequired", "required"),
            IsHidden = GetBoolProp(el, "is_hidden", "isHidden", "hidden"),
            ControlId = GetStringProp(el, "control_id", "controlId")
        };

        private static BpfStageBranchEntry ParseSimpleBranchObject(JsonElement el) => new()
        {
            BranchLabel = GetStringProp(el, "branch_label", "branchLabel", "label", "name"),
            Condition = ExtractConditionExpression(el),
            TargetStageId = GetStringProp(el, "target_stage_id", "targetStageId", "next_stage_id", "nextStageId", "to"),
            TargetStageName = GetStringProp(el, "target_stage_name", "targetStageName"),
            IsElse = GetBoolProp(el, "is_else", "isElse")
        };

        // ─────────────────────────────────────────────────────────────────────
        // JSON helpers
        // ─────────────────────────────────────────────────────────────────────

        internal static string? ExtractDefinitionJson(McpPayload payload)
        {
            if (payload.HasKey("definition"))
            {
                var raw = payload.GetJsonString("definition");
                if (!string.IsNullOrWhiteSpace(raw)) return raw;
            }
            if (payload.HasKey("definition_json"))
            {
                var raw = payload.GetJsonString("definition_json");
                if (!string.IsNullOrWhiteSpace(raw)) return raw;
            }
            return null;
        }

        private static bool IsDataverseClientDataTree(JsonElement root)
        {
            if (TryGetPropertyIgnoreCase(root, "__class", out _)) return true;
            return TryGetStepsList(root, out _);
        }

        private static string? GetClassName(JsonElement el) =>
            TryGetPropertyIgnoreCase(el, "__class", out var prop) && prop.ValueKind == JsonValueKind.String
                ? prop.GetString()
                : null;

        private static bool IsClass(string? className, string prefix) =>
            !string.IsNullOrEmpty(className) &&
            (className.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(className, prefix, StringComparison.OrdinalIgnoreCase));

        private static bool TryGetStepsList(JsonElement el, out JsonElement listEl) =>
            TryGetChildList(el, "steps", out listEl);

        private static bool TryGetChildList(JsonElement el, string propertyName, out JsonElement listEl)
        {
            listEl = default;
            if (!TryGetPropertyIgnoreCase(el, propertyName, out var container))
                return false;
            if (container.ValueKind == JsonValueKind.Array)
            {
                listEl = container;
                return true;
            }
            if (container.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(container, "list", out var list) &&
                list.ValueKind == JsonValueKind.Array)
            {
                listEl = list;
                return true;
            }
            return false;
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement el, string name, out JsonElement value)
        {
            value = default;
            if (el.ValueKind != JsonValueKind.Object) return false;
            if (el.TryGetProperty(name, out value)) return true;
            foreach (var prop in el.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
            return false;
        }

        private static bool HasAnyProperty(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(el, name, out _)) return true;
            }
            return false;
        }

        private static string? GetStringProp(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(el, name, out var val))
                {
                    if (val.ValueKind == JsonValueKind.String)
                    {
                        var s = val.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
                    }
                    else if (val.ValueKind == JsonValueKind.Number)
                    {
                        return val.GetRawText();
                    }
                }
            }
            return null;
        }

        private static bool GetBoolProp(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(el, name, out var val))
                {
                    if (val.ValueKind == JsonValueKind.True) return true;
                    if (val.ValueKind == JsonValueKind.False) return false;
                    if (val.ValueKind == JsonValueKind.String && bool.TryParse(val.GetString(), out var parsed))
                        return parsed;
                }
            }
            return false;
        }

        private static int? GetNullableIntProp(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(el, name, out var val))
                {
                    if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var i))
                        return i;
                    if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out var parsed))
                        return parsed;
                }
            }
            return null;
        }

        private static string? NullIfEmpty(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string EscapeXml(string value) =>
            value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&apos;").Replace("\"", "&quot;");

        // ─────────────────────────────────────────────────────────────────────
        // Internal graph DTOs
        // ─────────────────────────────────────────────────────────────────────

        internal sealed class BpfParsedClientData
        {
            public List<string> StageOrder { get; } = new();
            public List<BpfGraphStageInput> Stages { get; } = new();
        }

        internal sealed class BpfGraphInput
        {
            public string Mode { get; set; } = "definition";
            public string? WorkflowId { get; set; }
            public string? Name { get; set; }
            public string? UniqueName { get; set; }
            public string? PrimaryEntity { get; set; }
            public string? Status { get; set; }
            public string? EntryStageId { get; set; }
            public int? ActiveInstanceCount { get; set; }
            public List<BpfGraphStageInput> Stages { get; set; } = new();
        }

        internal sealed class BpfGraphStageInput
        {
            public string? StageId { get; set; }
            public string? StageName { get; set; }
            public string? StageCategory { get; set; }
            public string? PrimaryEntity { get; set; }
            public string? RelationshipName { get; set; }
            public string? RelationshipAttributeName { get; set; }
            public string? NextStageId { get; set; }
            public int? Order { get; set; }
            public List<BpfStageStepEntry> Steps { get; set; } = new();
            public List<BpfStageBranchEntry> Branches { get; set; } = new();
        }

        internal sealed class BpfValidationIssue
        {
            [JsonPropertyName("severity")]
            public string Severity { get; set; } = "error";

            [JsonPropertyName("code")]
            public string Code { get; set; } = "";

            [JsonPropertyName("stageId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? StageId { get; set; }

            [JsonPropertyName("stageName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? StageName { get; set; }

            [JsonPropertyName("message")]
            public string Message { get; set; } = "";
        }

        internal sealed class BpfGraphNode
        {
            [JsonPropertyName("stageId")]
            public string StageId { get; set; } = "";

            [JsonPropertyName("stageName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? StageName { get; set; }

            [JsonPropertyName("stageCategory")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? StageCategory { get; set; }

            [JsonPropertyName("primaryEntity")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? PrimaryEntity { get; set; }

            [JsonPropertyName("order")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? Order { get; set; }

            [JsonPropertyName("stepCount")]
            public int StepCount { get; set; }

            [JsonPropertyName("requiredStepCount")]
            public int RequiredStepCount { get; set; }

            [JsonPropertyName("steps")]
            public List<BpfStageStepEntry> Steps { get; set; } = new();

            [JsonPropertyName("isEntryStage")]
            public bool IsEntryStage { get; set; }

            [JsonPropertyName("isReachable")]
            public bool IsReachable { get; set; }
        }

        internal sealed class BpfGraphEdge
        {
            [JsonPropertyName("fromStageId")]
            public string FromStageId { get; set; } = "";

            [JsonPropertyName("toStageId")]
            public string ToStageId { get; set; } = "";

            [JsonPropertyName("kind")]
            public string Kind { get; set; } = "next";

            [JsonPropertyName("branchLabel")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? BranchLabel { get; set; }

            [JsonPropertyName("condition")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Condition { get; set; }

            [JsonPropertyName("isElse")]
            public bool IsElse { get; set; }

            [JsonPropertyName("targetExists")]
            public bool TargetExists { get; set; }
        }
    }
}
