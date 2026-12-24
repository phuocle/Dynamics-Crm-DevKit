#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    internal enum BusinessRuleScopeKind
    {
        Entity = 2,
        AllForms = 1,
        Form = 3
    }

    internal enum BusinessRuleValueType
    {
        String,
        Memo,
        Boolean,
        Integer,
        BigInt,
        Decimal,
        Float,
        Money,
        DateOnly,
        DateTime,
        Picklist,
        State,
        Status,
        Lookup,
        Customer,
        Owner,
        Image
    }

    internal enum BusinessRuleConditionOperator
    {
        Equal,
        NotEqual,
        GreaterThan,
        GreaterEqual,
        LessThan,
        LessEqual,
        Contains,
        DoesNotContain,
        BeginsWith,
        DoesNotBeginWith,
        EndsWith,
        DoesNotEndWith,
        Null,
        NotNull
    }

    internal enum BusinessRuleFormulaOperator
    {
        Add,
        Subtract,
        Multiply,
        Divide
    }

    internal enum BusinessRuleActionKind
    {
        Lock,
        Unlock,
        Show,
        Hide,
        SetRequired,
        SetOptional,
        SetValue,
        Clear,
        SetDefault,
        ShowError,
        Recommendation
    }

    /// <summary>
    /// Raw JSON-authored Business Rule definition before Dataverse metadata validation.
    /// </summary>
    internal sealed class BusinessRuleDefinition
    {
        public string? Name { get; init; }
        public string? Description { get; init; }
        public string? Scope { get; init; }
        public string? Form { get; init; }
        public List<BusinessRuleBranchDefinition> Branches { get; init; } = [];

        internal static BusinessRuleDefinition Parse(JsonNode? node, out List<BusinessRuleValidationIssue> errors)
        {
            errors = [];
            if (node is JsonValue val && val.TryGetValue<string>(out var rawJson))
            {
                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    errors.Add(new BusinessRuleValidationIssue("INVALID_DEFINITION", "$", "Business rule definition JSON cannot be empty."));
                    return new BusinessRuleDefinition();
                }
                try
                {
                    node = JsonNode.Parse(rawJson);
                }
                catch (JsonException ex)
                {
                    errors.Add(new BusinessRuleValidationIssue("INVALID_JSON", "$", $"Invalid JSON in business rule definition: {ex.Message}"));
                    return new BusinessRuleDefinition();
                }
            }

            if (node is not JsonObject obj)
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_DEFINITION", "$", "Business rule definition must be a JSON object."));
                return new BusinessRuleDefinition();
            }

            CheckAllowedKeys(obj, "$", ["name", "description", "scope", "form", "form_id", "branches"], errors, BpfStageKeys);
            ReportBpfStageProperties(obj, "$", errors);

            var branches = new List<BusinessRuleBranchDefinition>();
            if (obj["branches"] is JsonArray branchArr)
            {
                for (var i = 0; i < branchArr.Count; i++)
                {
                    var path = $"$.branches[{i}]";
                    if (branchArr[i] is not JsonObject branchObj)
                    {
                        errors.Add(new BusinessRuleValidationIssue("INVALID_BRANCH", path, "Each branch must be a JSON object."));
                        continue;
                    }
                    branches.Add(ParseBranch(branchObj, path, errors));
                }
            }
            else if (obj["branches"] != null)
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_BRANCHES", "$.branches", "branches must be a JSON array."));
            }

            return new BusinessRuleDefinition
            {
                Name = ReadString(obj, "name", "$", errors),
                Description = ReadString(obj, "description", "$", errors),
                Scope = ReadString(obj, "scope", "$", errors),
                Form = ReadString(obj, "form", "$", errors) ?? ReadString(obj, "form_id", "$", errors),
                Branches = branches
            };
        }

        private static readonly HashSet<string> NestedBranchKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "branches", "nested_branches", "nestedBranches", "children",
            "sub_branches", "subBranches", "else_branch", "elseBranch",
            "then_branch", "thenBranch", "if", "nested_if", "nestedIf"
        };

        private static readonly HashSet<string> ActionNestedKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "branches", "nested_branches", "nestedBranches", "children",
            "sub_branches", "subBranches", "else_branch", "elseBranch",
            "then_branch", "thenBranch", "if", "nested_if", "nestedIf",
            "conditions", "rules", "then", "else"
        };

        private static readonly HashSet<string> NestedActionTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "if", "else_if", "elseif", "else", "branch", "nested_if", "condition"
        };

        private static readonly HashSet<string> BpfStageKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "bpf_stage", "bpfStage", "stage", "stage_id", "stageId",
            "process_stage", "processStage", "bpf", "bpf_name", "bpfName",
            "process_name", "processName"
        };

        private static readonly HashSet<string> RelatedEntityKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "related_entity", "relatedEntity", "lookup_path", "lookupPath",
            "relationship", "related_table", "relatedTable"
        };

        private static BusinessRuleBranchDefinition ParseBranch(JsonObject obj, string path, List<BusinessRuleValidationIssue> errors)
        {
            var ignoredKeys = new HashSet<string>(NestedBranchKeys, StringComparer.OrdinalIgnoreCase);
            ignoredKeys.UnionWith(BpfStageKeys);
            CheckAllowedKeys(obj, path, ["name", "description", "is_else", "logic", "conditions", "rules", "actions", "steps"], errors, ignoredKeys);

            var hasNestedBranches = ReportNestedBranches(obj, path, NestedBranchKeys, errors);
            ReportBpfStageProperties(obj, path, errors);

            var conditionsNode = obj["conditions"] ?? obj["rules"];
            var conditions = new List<BusinessRuleConditionDefinition>();
            if (conditionsNode is JsonArray condArr)
            {
                for (var i = 0; i < condArr.Count; i++)
                {
                    var cPath = $"{path}.conditions[{i}]";
                    if (condArr[i] is not JsonObject condObj)
                    {
                        errors.Add(new BusinessRuleValidationIssue("INVALID_CONDITION", cPath, "Each condition must be a JSON object."));
                        continue;
                    }
                    conditions.Add(ParseCondition(condObj, cPath, errors));
                }
            }
            else if (conditionsNode != null)
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_CONDITIONS", $"{path}.conditions", "conditions must be a JSON array."));
            }

            var actionsNode = obj["actions"] ?? obj["steps"];
            var actions = new List<BusinessRuleActionDefinition>();
            if (actionsNode is JsonArray actArr)
            {
                for (var i = 0; i < actArr.Count; i++)
                {
                    var aPath = $"{path}.actions[{i}]";
                    if (actArr[i] is not JsonObject actObj)
                    {
                        errors.Add(new BusinessRuleValidationIssue("INVALID_ACTION", aPath, "Each action must be a JSON object."));
                        continue;
                    }
                    actions.Add(ParseAction(actObj, aPath, errors));
                }
            }
            else if (actionsNode != null)
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_ACTIONS", $"{path}.actions", "actions must be a JSON array."));
            }

            return new BusinessRuleBranchDefinition
            {
                Name = ReadString(obj, "name", path, errors) ?? ReadString(obj, "description", path, errors),
                IsElse = ReadBool(obj, "is_else", path, errors) ?? false,
                Logic = ReadString(obj, "logic", path, errors),
                HasNestedBranches = hasNestedBranches,
                Conditions = conditions,
                Actions = actions
            };
        }

        private static BusinessRuleConditionDefinition ParseCondition(JsonObject obj, string path, List<BusinessRuleValidationIssue> errors)
        {
            var ignoredKeys = new HashSet<string>(BpfStageKeys, StringComparer.OrdinalIgnoreCase);
            ignoredKeys.UnionWith(RelatedEntityKeys);
            CheckAllowedKeys(obj, path, ["field", "operator", "op", "value", "compare_field", "lookup", "formula"], errors, ignoredKeys);

            var bpfStageProps = CollectMatchingProperties(obj, BpfStageKeys);
            var relatedEntityProps = CollectMatchingProperties(obj, RelatedEntityKeys);

            JsonElement? valueElement = null;
            var hasValue = obj.ContainsKey("value");
            if (hasValue && obj["value"] != null)
                valueElement = JsonSerializer.SerializeToElement(obj["value"]);

            BusinessRuleLookupDefinition? lookup = null;
            if (obj["lookup"] != null)
            {
                if (obj["lookup"] is JsonObject lookupObj)
                    lookup = ParseLookup(lookupObj, $"{path}.lookup", errors);
                else
                    errors.Add(new BusinessRuleValidationIssue("INVALID_LOOKUP", $"{path}.lookup", "lookup must be a JSON object with entity and id."));
            }

            BusinessRuleFormulaDefinition? formula = null;
            if (obj["formula"] != null)
            {
                if (obj["formula"] is JsonObject formulaObj)
                    formula = ParseFormula(formulaObj, $"{path}.formula", errors);
                else
                    errors.Add(new BusinessRuleValidationIssue("INVALID_FORMULA", $"{path}.formula", "formula must be a JSON object."));
            }

            return new BusinessRuleConditionDefinition
            {
                Field = ReadString(obj, "field", path, errors),
                Operator = ReadString(obj, "operator", path, errors) ?? ReadString(obj, "op", path, errors),
                HasValue = hasValue,
                Value = valueElement,
                CompareField = ReadString(obj, "compare_field", path, errors),
                Lookup = lookup,
                Formula = formula,
                BpfStageProperties = bpfStageProps,
                RelatedEntityProperties = relatedEntityProps
            };
        }

        private static BusinessRuleActionDefinition ParseAction(JsonObject obj, string path, List<BusinessRuleValidationIssue> errors)
        {
            var actionType = obj.TryGetPropertyValue("type", out var typeNode) && typeNode is JsonValue tv && tv.TryGetValue<string>(out var ts)
                ? ts?.Trim()
                : null;
            var hasNestedActionType = !string.IsNullOrEmpty(actionType) && NestedActionTypes.Contains(actionType);
            var hasNestedActionKey = false;
            foreach (var kv in obj)
            {
                if (ActionNestedKeys.Contains(kv.Key))
                {
                    hasNestedActionKey = true;
                    break;
                }
            }

            if (hasNestedActionType || hasNestedActionKey)
            {
                var emittedChild = ReportNestedBranches(obj, path, NestedBranchKeys, errors);
                if (!emittedChild)
                {
                    errors.Add(new BusinessRuleValidationIssue(
                        "NESTED_BRANCH_NOT_SUPPORTED",
                        path,
                        "Dataverse Business Rule XAML cannot faithfully represent nested IF/conditional actions inside a branch without altering branch semantics. Write is blocked without flattening or dropping conditions.",
                        "Rewrite as mutually exclusive top-level IF / ELSE IF / ELSE branches if semantics allow, or use a JavaScript form script / Plug-in."));
                }

                return new BusinessRuleActionDefinition
                {
                    Type = actionType,
                    IsNestedBranch = true
                };
            }

            var ignoredKeys = new HashSet<string>(BpfStageKeys, StringComparer.OrdinalIgnoreCase);
            ignoredKeys.UnionWith(RelatedEntityKeys);
            CheckAllowedKeys(obj, path,
                ["type", "field", "label", "value", "source_field", "lookup", "formula", "message", "title", "details", "language_code", "actions"],
                errors, ignoredKeys);

            var bpfStageProps = CollectMatchingProperties(obj, BpfStageKeys);
            var relatedEntityProps = CollectMatchingProperties(obj, RelatedEntityKeys);

            JsonElement? valueElement = null;
            var hasValue = obj.ContainsKey("value");
            if (hasValue && obj["value"] != null)
                valueElement = JsonSerializer.SerializeToElement(obj["value"]);

            BusinessRuleLookupDefinition? lookup = null;
            if (obj["lookup"] != null)
            {
                if (obj["lookup"] is JsonObject lookupObj)
                    lookup = ParseLookup(lookupObj, $"{path}.lookup", errors);
                else
                    errors.Add(new BusinessRuleValidationIssue("INVALID_LOOKUP", $"{path}.lookup", "lookup must be a JSON object with entity and id."));
            }

            BusinessRuleFormulaDefinition? formula = null;
            if (obj["formula"] != null)
            {
                if (obj["formula"] is JsonObject formulaObj)
                    formula = ParseFormula(formulaObj, $"{path}.formula", errors);
                else
                    errors.Add(new BusinessRuleValidationIssue("INVALID_FORMULA", $"{path}.formula", "formula must be a JSON object."));
            }

            var childActions = new List<BusinessRuleActionDefinition>();
            if (obj["actions"] is JsonArray childArr)
            {
                for (var i = 0; i < childArr.Count; i++)
                {
                    var cPath = $"{path}.actions[{i}]";
                    if (childArr[i] is not JsonObject childObj)
                    {
                        errors.Add(new BusinessRuleValidationIssue("INVALID_ACTION", cPath, "Each recommendation apply action must be a JSON object."));
                        continue;
                    }
                    childActions.Add(ParseAction(childObj, cPath, errors));
                }
            }
            else if (obj["actions"] != null)
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_ACTIONS", $"{path}.actions", "Recommendation actions must be a JSON array."));
            }

            return new BusinessRuleActionDefinition
            {
                Type = ReadString(obj, "type", path, errors),
                Field = ReadString(obj, "field", path, errors),
                Label = ReadString(obj, "label", path, errors),
                HasValue = hasValue,
                Value = valueElement,
                SourceField = ReadString(obj, "source_field", path, errors),
                Lookup = lookup,
                Formula = formula,
                Message = ReadString(obj, "message", path, errors),
                Title = ReadString(obj, "title", path, errors),
                Details = ReadString(obj, "details", path, errors),
                LanguageCode = ReadInt(obj, "language_code", path, errors),
                Actions = childActions,
                BpfStageProperties = bpfStageProps,
                RelatedEntityProperties = relatedEntityProps
            };
        }

        private static BusinessRuleLookupDefinition ParseLookup(JsonObject obj, string path, List<BusinessRuleValidationIssue> errors)
        {
            CheckAllowedKeys(obj, path, ["entity", "target_entity", "id", "record_id", "name"], errors);
            return new BusinessRuleLookupDefinition
            {
                Entity = ReadString(obj, "entity", path, errors) ?? ReadString(obj, "target_entity", path, errors),
                Id = ReadString(obj, "id", path, errors) ?? ReadString(obj, "record_id", path, errors),
                Name = ReadString(obj, "name", path, errors)
            };
        }

        private static BusinessRuleFormulaDefinition ParseFormula(JsonObject obj, string path, List<BusinessRuleValidationIssue> errors)
        {
            CheckAllowedKeys(obj, path, ["field", "op", "operator", "value", "value_field", "days", "hours", "minutes", "months", "years"], errors);

            JsonElement? valueElement = null;
            var hasValue = obj.ContainsKey("value");
            if (hasValue && obj["value"] != null)
                valueElement = JsonSerializer.SerializeToElement(obj["value"]);

            return new BusinessRuleFormulaDefinition
            {
                Field = ReadString(obj, "field", path, errors),
                Operator = ReadString(obj, "op", path, errors) ?? ReadString(obj, "operator", path, errors),
                HasValue = hasValue,
                Value = valueElement,
                ValueField = ReadString(obj, "value_field", path, errors),
                Days = ReadInt(obj, "days", path, errors),
                Hours = ReadInt(obj, "hours", path, errors),
                Minutes = ReadInt(obj, "minutes", path, errors),
                Months = ReadInt(obj, "months", path, errors),
                Years = ReadInt(obj, "years", path, errors)
            };
        }

        private static void CheckAllowedKeys(JsonObject obj, string path, HashSet<string> allowed, List<BusinessRuleValidationIssue> errors, HashSet<string>? handledElsewhere = null)
        {
            foreach (var kv in obj)
            {
                if (handledElsewhere != null && handledElsewhere.Contains(kv.Key))
                    continue;
                if (!allowed.Contains(kv.Key))
                {
                    errors.Add(new BusinessRuleValidationIssue(
                        "UNKNOWN_PROPERTY",
                        $"{path}.{kv.Key}",
                        $"Unknown property '{kv.Key}'. Allowed keys: {string.Join(", ", allowed)}."));
                }
            }
        }

        private static bool ReportNestedBranches(JsonObject obj, string path, HashSet<string> nestedKeys, List<BusinessRuleValidationIssue> errors)
        {
            var found = false;
            foreach (var kv in obj)
            {
                if (!nestedKeys.Contains(kv.Key)) continue;
                found = true;
                var keyPath = $"{path}.{kv.Key}";
                if (kv.Value is JsonArray arr && arr.Count > 0)
                {
                    for (var i = 0; i < arr.Count; i++)
                    {
                        var childPath = $"{keyPath}[{i}]";
                        var childName = arr[i] is JsonObject childObj && childObj.TryGetPropertyValue("name", out var n) && n is JsonValue nv && nv.TryGetValue<string>(out var ns) && !string.IsNullOrWhiteSpace(ns)
                            ? $" '{ns.Trim()}'"
                            : "";
                        errors.Add(new BusinessRuleValidationIssue(
                            "NESTED_BRANCH_NOT_SUPPORTED",
                            childPath,
                            $"Nested IF branch{childName} at '{childPath}' cannot be faithfully represented in flat Dataverse Business Rule XAML without altering branch semantics. Write is blocked without flattening or dropping conditions.",
                            "Rewrite as mutually exclusive top-level IF / ELSE IF / ELSE branches if semantics allow, or use a JavaScript form script / Plug-in."));
                    }
                }
                else
                {
                    errors.Add(new BusinessRuleValidationIssue(
                        "NESTED_BRANCH_NOT_SUPPORTED",
                        keyPath,
                        "Dataverse Business Rules do not support nested IF branches inside another branch without altering branch semantics. Write is blocked without flattening or dropping conditions.",
                        "Rewrite as mutually exclusive top-level IF / ELSE IF / ELSE branches if semantics allow, or use a JavaScript form script / Plug-in."));
                }
            }
            return found;
        }

        private static void ReportBpfStageProperties(JsonObject obj, string path, List<BusinessRuleValidationIssue> errors)
        {
            foreach (var kv in obj)
            {
                if (!BpfStageKeys.Contains(kv.Key)) continue;
                var valText = FormatPropertyValue(kv.Value);
                var propDesc = string.IsNullOrEmpty(valText) ? $"'{kv.Key}'" : $"'{kv.Key}={valText}'";
                errors.Add(new BusinessRuleValidationIssue(
                    "unsupported_bpf_stage_condition",
                    $"{path}.{kv.Key}",
                    $"Business Rules cannot evaluate Business Process Flow (BPF) stage property {propDesc} in any scope ('entity', 'all_forms', 'form'). Write is blocked without dropping the condition or publishing a partial rule.",
                    "Use the BPF Designer to configure stage-specific steps or conditional branches, or implement custom logic with a JavaScript form script / Plug-in."));
            }
        }

        private static List<KeyValuePair<string, string?>> CollectMatchingProperties(JsonObject obj, HashSet<string> keys)
        {
            var matches = new List<KeyValuePair<string, string?>>();
            foreach (var kv in obj)
            {
                if (keys.Contains(kv.Key))
                    matches.Add(new KeyValuePair<string, string?>(kv.Key, FormatPropertyValue(kv.Value)));
            }
            return matches;
        }

        private static string? FormatPropertyValue(JsonNode? node)
        {
            if (node == null) return null;
            if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s;
            return node.ToJsonString();
        }

        private static string? ReadString(JsonObject obj, string key, string path, List<BusinessRuleValidationIssue> errors)
        {
            if (!obj.TryGetPropertyValue(key, out var node) || node == null) return null;
            if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s;
            errors.Add(new BusinessRuleValidationIssue("INVALID_TYPE", $"{path}.{key}", $"Property '{key}' must be a string."));
            return null;
        }

        private static bool? ReadBool(JsonObject obj, string key, string path, List<BusinessRuleValidationIssue> errors)
        {
            if (!obj.TryGetPropertyValue(key, out var node) || node == null) return null;
            if (node is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
            errors.Add(new BusinessRuleValidationIssue("INVALID_TYPE", $"{path}.{key}", $"Property '{key}' must be a boolean."));
            return null;
        }

        private static int? ReadInt(JsonObject obj, string key, string path, List<BusinessRuleValidationIssue> errors)
        {
            if (!obj.TryGetPropertyValue(key, out var node) || node == null) return null;
            if (node is JsonValue v && v.TryGetValue<int>(out var i)) return i;
            errors.Add(new BusinessRuleValidationIssue("INVALID_TYPE", $"{path}.{key}", $"Property '{key}' must be an integer."));
            return null;
        }
    }

    internal sealed class BusinessRuleBranchDefinition
    {
        public string? Name { get; init; }
        public bool IsElse { get; init; }
        public string? Logic { get; init; }
        public bool HasNestedBranches { get; init; }
        public List<BusinessRuleConditionDefinition> Conditions { get; init; } = [];
        public List<BusinessRuleActionDefinition> Actions { get; init; } = [];
    }

    internal sealed class BusinessRuleConditionDefinition
    {
        public string? Field { get; init; }
        public string? Operator { get; init; }
        public bool HasValue { get; init; }
        public JsonElement? Value { get; init; }
        public string? CompareField { get; init; }
        public BusinessRuleLookupDefinition? Lookup { get; init; }
        public BusinessRuleFormulaDefinition? Formula { get; init; }
        public List<KeyValuePair<string, string?>> BpfStageProperties { get; init; } = [];
        public List<KeyValuePair<string, string?>> RelatedEntityProperties { get; init; } = [];
    }

    internal sealed class BusinessRuleActionDefinition
    {
        public string? Type { get; init; }
        public string? Field { get; init; }
        public string? Label { get; init; }
        public bool HasValue { get; init; }
        public JsonElement? Value { get; init; }
        public string? SourceField { get; init; }
        public BusinessRuleLookupDefinition? Lookup { get; init; }
        public BusinessRuleFormulaDefinition? Formula { get; init; }
        public string? Message { get; init; }
        public string? Title { get; init; }
        public string? Details { get; init; }
        public int? LanguageCode { get; init; }
        public bool IsNestedBranch { get; init; }
        public List<BusinessRuleActionDefinition> Actions { get; init; } = [];
        public List<KeyValuePair<string, string?>> BpfStageProperties { get; init; } = [];
        public List<KeyValuePair<string, string?>> RelatedEntityProperties { get; init; } = [];
    }

    internal sealed class BusinessRuleLookupDefinition
    {
        public string? Entity { get; init; }
        public string? Id { get; init; }
        public string? Name { get; init; }
    }

    internal sealed class BusinessRuleFormulaDefinition
    {
        public string? Field { get; init; }
        public string? Operator { get; init; }
        public bool HasValue { get; init; }
        public JsonElement? Value { get; init; }
        public string? ValueField { get; init; }
        public int? Days { get; init; }
        public int? Hours { get; init; }
        public int? Minutes { get; init; }
        public int? Months { get; init; }
        public int? Years { get; init; }
    }

    internal sealed record BusinessRuleValidationIssue(string Code, string Path, string Message, string? Suggestion = null);

    // ── Resolved IR consumed by BusinessRuleXamlCompiler ─────────────────────

    internal sealed class ResolvedBusinessRule
    {
        public required string EntityName { get; init; }
        public required string Name { get; init; }
        public string? Description { get; init; }
        public required BusinessRuleScopeKind Scope { get; init; }
        public Guid? FormId { get; init; }
        public string? FormName { get; init; }
        public required List<ResolvedBranch> Branches { get; init; }
        public int ProcessTriggerScope => Scope == BusinessRuleScopeKind.Entity ? 2 : 1;
    }

    internal sealed class ResolvedBranch
    {
        public string? Description { get; init; }
        public bool IsElse { get; init; }
        public bool IsOrLogic { get; init; }
        public List<ResolvedCondition> Conditions { get; init; } = [];
        public List<ResolvedAction> Actions { get; init; } = [];
    }

    internal sealed class ResolvedCondition
    {
        public required string Field { get; init; }
        public required BusinessRuleValueType FieldType { get; init; }
        public required BusinessRuleConditionOperator Operator { get; init; }
        public ResolvedTypedValue? LiteralValue { get; init; }
        public string? CompareField { get; init; }
        public ResolvedFormula? Formula { get; init; }
    }

    internal sealed class ResolvedAction
    {
        public required BusinessRuleActionKind Kind { get; init; }
        public required string Field { get; init; }
        public required BusinessRuleValueType FieldType { get; init; }
        public string? Label { get; init; }
        public ResolvedTypedValue? LiteralValue { get; init; }
        public string? SourceField { get; init; }
        public ResolvedFormula? Formula { get; init; }
        public string? Message { get; init; }
        public string? Title { get; init; }
        public string? Details { get; init; }
        public int LanguageCode { get; init; } = 1033;
        public List<ResolvedAction> ChildActions { get; init; } = [];
    }

    internal sealed class ResolvedTypedValue
    {
        public required BusinessRuleValueType ValueType { get; init; }
        /// <summary>Formatted Dataverse CreateCrmType literal value (e.g., "100", "1", "2026-12-25T00:00:00", "100000001").</summary>
        public string? FormattedValue { get; init; }
        /// <summary>Optional 3rd CreateCrmType parameter ("String", "Picklist", "State", "Status").</summary>
        public string? SubType { get; init; }
        // Lookup / Customer / Owner fields
        public string? LookupEntity { get; init; }
        public Guid? LookupId { get; init; }
        /// <summary>Display name already encoded for Dataverse EntityReference (space -> &#160;, comma -> &#44;).</summary>
        public string? LookupEncodedName { get; init; }
    }

    internal sealed class ResolvedFormula
    {
        public required string LeftField { get; init; }
        public required BusinessRuleValueType ResultType { get; init; }
        public required BusinessRuleFormulaOperator Operator { get; init; }
        public ResolvedTypedValue? RightLiteral { get; init; }
        public string? RightField { get; init; }
        public ResolvedTimeSpan? RightTimeSpan { get; init; }
    }

    internal sealed record ResolvedTimeSpan(int Years, int Months, int Days, int Hours, int Minutes);
}
