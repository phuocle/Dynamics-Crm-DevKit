#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula
{
    /// <summary>
    /// Structured JSON definition for a Dataverse Calculated Column (SourceType = 1).
    /// Supports either a branched IF / ELSE IF / ELSE list (<c>branches</c>)
    /// or a single unconditional expression (<c>value</c>).
    /// </summary>
    internal sealed class CalculatedColumnDefinition
    {
        public List<CalcBranchDef> Branches { get; } = new();

        public static CalculatedColumnDefinition Parse(JsonNode? node, out List<CalcValidationIssue> errors)
        {
            errors = new List<CalcValidationIssue>();
            var def = new CalculatedColumnDefinition();

            if (node == null)
            {
                errors.Add(new CalcValidationIssue("calculated_definition", "calculated_definition must be a JSON object."));
                return def;
            }

            if (node is JsonValue jv && jv.TryGetValue<string>(out var rawJson))
            {
                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    errors.Add(new CalcValidationIssue("calculated_definition", "calculated_definition cannot be empty."));
                    return def;
                }
                try
                {
                    node = JsonNode.Parse(rawJson);
                }
                catch (JsonException ex)
                {
                    errors.Add(new CalcValidationIssue("calculated_definition", $"calculated_definition is not valid JSON: {ex.Message}"));
                    return def;
                }
            }

            if (node is not JsonObject root)
            {
                errors.Add(new CalcValidationIssue("calculated_definition", "calculated_definition must be a JSON object."));
                return def;
            }

            var hasBranches = root.TryGetPropertyValue("branches", out var branchesNode) && branchesNode != null;
            var hasRootValue = root.TryGetPropertyValue("value", out var rootValueNode) && rootValueNode != null;

            foreach (var kv in root)
            {
                if (kv.Key is not ("branches" or "value"))
                    errors.Add(new CalcValidationIssue(kv.Key, $"Unknown property '{kv.Key}' on calculated_definition. Expected 'branches' or 'value'."));
            }

            if (hasBranches && hasRootValue)
            {
                errors.Add(new CalcValidationIssue("calculated_definition", "Specify either 'branches' or top-level 'value' (unconditional), not both."));
                return def;
            }

            if (!hasBranches && !hasRootValue)
            {
                errors.Add(new CalcValidationIssue("calculated_definition", "calculated_definition must specify 'branches' (array) or 'value' (unconditional expression)."));
                return def;
            }

            if (hasRootValue)
            {
                var expr = ParseExpr(rootValueNode, "value", errors);
                def.Branches.Add(new CalcBranchDef
                {
                    IsElse = true,
                    Value = expr
                });
                return def;
            }

            if (branchesNode is not JsonArray arr || arr.Count == 0)
            {
                errors.Add(new CalcValidationIssue("branches", "'branches' must be a non-empty JSON array."));
                return def;
            }

            for (var i = 0; i < arr.Count; i++)
            {
                var path = $"branches[{i}]";
                if (arr[i] is not JsonObject branchObj)
                {
                    errors.Add(new CalcValidationIssue(path, "Each branch must be a JSON object."));
                    continue;
                }

                var branch = new CalcBranchDef();
                foreach (var kv in branchObj)
                {
                    if (kv.Key is not ("logic" or "conditions" or "is_else" or "value"))
                        errors.Add(new CalcValidationIssue($"{path}.{kv.Key}", $"Unknown branch property '{kv.Key}'. Expected 'logic', 'conditions', 'is_else', or 'value'."));
                }

                if (branchObj.TryGetPropertyValue("is_else", out var isElseNode) && isElseNode != null)
                {
                    if (isElseNode is JsonValue ev && ev.TryGetValue<bool>(out var b))
                        branch.IsElse = b;
                    else
                        errors.Add(new CalcValidationIssue($"{path}.is_else", "'is_else' must be a boolean."));
                }

                if (branchObj.TryGetPropertyValue("logic", out var logicNode) && logicNode != null)
                {
                    var logicRaw = logicNode is JsonValue lv && lv.TryGetValue<string>(out var ls) ? ls.Trim().ToLowerInvariant() : null;
                    if (logicRaw is "and" or "or")
                        branch.Logic = logicRaw;
                    else
                        errors.Add(new CalcValidationIssue($"{path}.logic", "'logic' must be 'and' or 'or'."));
                }

                if (branchObj.TryGetPropertyValue("conditions", out var condsNode) && condsNode != null)
                {
                    if (condsNode is not JsonArray condsArr)
                    {
                        errors.Add(new CalcValidationIssue($"{path}.conditions", "'conditions' must be a JSON array."));
                    }
                    else
                    {
                        for (var j = 0; j < condsArr.Count; j++)
                        {
                            var cond = ParseCondition(condsArr[j], $"{path}.conditions[{j}]", errors);
                            if (cond != null)
                                branch.Conditions.Add(cond);
                        }
                    }
                }

                if (!branchObj.TryGetPropertyValue("value", out var valNode) || valNode == null)
                {
                    errors.Add(new CalcValidationIssue($"{path}.value", "Each branch must specify 'value'."));
                }
                else
                {
                    branch.Value = ParseExpr(valNode, $"{path}.value", errors);
                }

                def.Branches.Add(branch);
            }

            return def;
        }

        private static CalcConditionDef? ParseCondition(JsonNode? node, string path, List<CalcValidationIssue> errors)
        {
            if (node is not JsonObject obj)
            {
                errors.Add(new CalcValidationIssue(path, "Each condition must be a JSON object."));
                return null;
            }

            foreach (var kv in obj)
            {
                if (kv.Key is not ("field" or "lookup" or "operator" or "value" or "value_field" or "value_lookup"))
                    errors.Add(new CalcValidationIssue($"{path}.{kv.Key}", $"Unknown condition property '{kv.Key}'. Expected 'field', 'operator', 'value', or 'value_field'."));
            }

            var fieldRef = ParseFieldRef(obj, "field", "lookup", path, errors);
            var opRaw = obj.TryGetPropertyValue("operator", out var opNode) && opNode is JsonValue ov && ov.TryGetValue<string>(out var os)
                ? os.Trim()
                : "";

            var normalizedOp = NormalizeConditionOperator(opRaw);
            if (normalizedOp == null)
            {
                errors.Add(new CalcValidationIssue($"{path}.operator",
                    $"Invalid or missing condition operator '{opRaw}'. Supported: equal, not_equal, greater_than, greater_equal, less_than, less_equal, contains, does_not_contain, begins_with, does_not_begin_with, ends_with, does_not_end_with, null, not_null."));
            }

            var hasValue = obj.TryGetPropertyValue("value", out var valNode) && valNode != null;
            var hasValueField = (obj.TryGetPropertyValue("value_field", out var vfNode) && vfNode != null) ||
                                (obj.TryGetPropertyValue("value_lookup", out var vlNode) && vlNode != null);

            CalcFieldRef? valueFieldRef = null;
            if (hasValueField)
                valueFieldRef = ParseFieldRef(obj, "value_field", "value_lookup", path, errors);

            object? literalValue = null;
            if (hasValue)
                literalValue = ExtractJsonScalar(valNode!, $"{path}.value", errors);

            return new CalcConditionDef
            {
                Field = fieldRef,
                Operator = normalizedOp ?? opRaw,
                HasValue = hasValue,
                Value = literalValue,
                ValueField = valueFieldRef,
                Path = path
            };
        }

        private static CalcExpr? ParseExpr(JsonNode? node, string path, List<CalcValidationIssue> errors)
        {
            if (node == null)
            {
                errors.Add(new CalcValidationIssue(path, "Expression cannot be null."));
                return null;
            }

            if (node is not JsonObject obj)
            {
                errors.Add(new CalcValidationIssue(path, "Expression must be a JSON object with 'field', 'literal', 'fn', or 'op'."));
                return null;
            }

            var hasField = obj.TryGetPropertyValue("field", out var fieldNode) && fieldNode != null;
            var hasLiteral = obj.TryGetPropertyValue("literal", out var litNode) && litNode != null;
            var hasFn = obj.TryGetPropertyValue("fn", out var fnNode) && fnNode != null;
            var hasOp = obj.TryGetPropertyValue("op", out var opNode) && opNode != null;

            var kindCount = (hasField ? 1 : 0) + (hasLiteral ? 1 : 0) + (hasFn ? 1 : 0) + (hasOp ? 1 : 0);
            if (kindCount != 1)
            {
                errors.Add(new CalcValidationIssue(path, "Expression object must specify exactly one of 'field', 'literal', 'fn', or 'op'."));
                return null;
            }

            if (hasField)
            {
                foreach (var kv in obj)
                {
                    if (kv.Key is not ("field" or "lookup"))
                        errors.Add(new CalcValidationIssue($"{path}.{kv.Key}", $"Unknown property '{kv.Key}' on field expression."));
                }
                var fieldRef = ParseFieldRef(obj, "field", "lookup", path, errors);
                return fieldRef == null ? null : new CalcFieldExpr(fieldRef, path);
            }

            if (hasLiteral)
            {
                foreach (var kv in obj)
                {
                    if (kv.Key is not "literal")
                        errors.Add(new CalcValidationIssue($"{path}.{kv.Key}", $"Unknown property '{kv.Key}' on literal expression."));
                }
                var scalar = ExtractJsonScalar(litNode!, $"{path}.literal", errors);
                return scalar == null ? null : new CalcLiteralExpr(scalar, path);
            }

            if (hasFn)
            {
                foreach (var kv in obj)
                {
                    if (kv.Key is not ("fn" or "args"))
                        errors.Add(new CalcValidationIssue($"{path}.{kv.Key}", $"Unknown property '{kv.Key}' on function expression. Expected 'fn' and optional 'args'."));
                }
                var fnRaw = fnNode is JsonValue fv && fv.TryGetValue<string>(out var fs) ? fs.Trim() : "";
                var fnNorm = NormalizeFunctionName(fnRaw);
                if (fnNorm == null)
                {
                    errors.Add(new CalcValidationIssue($"{path}.fn",
                        $"Unknown function '{fnRaw}'. Supported: Concat, TrimLeft, TrimRight, Now, AddHours, AddDays, AddWeeks, AddMonths, AddYears, SubtractHours, SubtractDays, SubtractWeeks, SubtractMonths, SubtractYears, DiffInMinutes, DiffInHours, DiffInDays, DiffInMonths, DiffInYears."));
                    return null;
                }

                var args = new List<CalcExpr>();
                if (obj.TryGetPropertyValue("args", out var argsNode) && argsNode != null)
                {
                    if (argsNode is not JsonArray argsArr)
                    {
                        errors.Add(new CalcValidationIssue($"{path}.args", "'args' must be a JSON array."));
                    }
                    else
                    {
                        for (var i = 0; i < argsArr.Count; i++)
                        {
                            var a = ParseExpr(argsArr[i], $"{path}.args[{i}]", errors);
                            if (a != null) args.Add(a);
                        }
                    }
                }
                return new CalcFunctionExpr(fnNorm, args, path);
            }

            // hasOp
            var opRaw = opNode is JsonValue ov && ov.TryGetValue<string>(out var os) ? os.Trim() : "";
            var opNorm = NormalizeArithmeticOperator(opRaw);
            if (opNorm == null)
            {
                errors.Add(new CalcValidationIssue($"{path}.op", $"Unknown arithmetic operator '{opRaw}'. Supported: add (+), subtract (-), multiply (*), divide (/), negate."));
                return null;
            }

            if (opNorm == "Negate")
            {
                foreach (var kv in obj)
                {
                    if (kv.Key is not ("op" or "operand"))
                        errors.Add(new CalcValidationIssue($"{path}.{kv.Key}", $"Unknown property '{kv.Key}' on negate expression. Expected 'op' and 'operand'."));
                }
                if (!obj.TryGetPropertyValue("operand", out var operandNode) || operandNode == null)
                {
                    errors.Add(new CalcValidationIssue($"{path}.operand", "'negate' expression requires 'operand'."));
                    return null;
                }
                var operand = ParseExpr(operandNode, $"{path}.operand", errors);
                return operand == null ? null : new CalcBinaryOpExpr("Subtract", new CalcLiteralExpr(0, path), operand, path);
            }

            foreach (var kv in obj)
            {
                if (kv.Key is not ("op" or "left" or "right"))
                    errors.Add(new CalcValidationIssue($"{path}.{kv.Key}", $"Unknown property '{kv.Key}' on arithmetic expression. Expected 'op', 'left', and 'right'."));
            }

            if (!obj.TryGetPropertyValue("left", out var leftNode) || leftNode == null)
                errors.Add(new CalcValidationIssue($"{path}.left", $"Operator '{opNorm}' requires 'left'."));
            if (!obj.TryGetPropertyValue("right", out var rightNode) || rightNode == null)
                errors.Add(new CalcValidationIssue($"{path}.right", $"Operator '{opNorm}' requires 'right'."));

            var left = leftNode != null ? ParseExpr(leftNode, $"{path}.left", errors) : null;
            var right = rightNode != null ? ParseExpr(rightNode, $"{path}.right", errors) : null;
            if (left == null || right == null) return null;

            return new CalcBinaryOpExpr(opNorm, left, right, path);
        }

        private static CalcFieldRef? ParseFieldRef(JsonObject obj, string fieldKey, string lookupKey, string path, List<CalcValidationIssue> errors)
        {
            var rawField = obj.TryGetPropertyValue(fieldKey, out var fNode) && fNode is JsonValue fv && fv.TryGetValue<string>(out var fs)
                ? fs.Trim()
                : "";
            var rawLookup = obj.TryGetPropertyValue(lookupKey, out var lNode) && lNode is JsonValue lv && lv.TryGetValue<string>(out var ls)
                ? ls.Trim()
                : "";

            if (string.IsNullOrWhiteSpace(rawField))
            {
                errors.Add(new CalcValidationIssue($"{path}.{fieldKey}", $"'{fieldKey}' is required and must be a non-empty string."));
                return null;
            }

            if (!string.IsNullOrEmpty(rawLookup))
            {
                if (rawField.Contains('.') || rawLookup.Contains('.'))
                {
                    errors.Add(new CalcValidationIssue($"{path}.{fieldKey}", "Only 1-level N:1 related references (<lookup>.<field>) are supported."));
                    return null;
                }
                return new CalcFieldRef(rawLookup.ToLowerInvariant(), rawField.ToLowerInvariant());
            }

            var dotIdx = rawField.IndexOf('.');
            if (dotIdx >= 0)
            {
                var parts = rawField.Split('.');
                if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
                {
                    errors.Add(new CalcValidationIssue($"{path}.{fieldKey}",
                        $"Invalid related field reference '{rawField}'. Only 1-level N:1 related references (<lookup>.<field>) are supported."));
                    return null;
                }
                return new CalcFieldRef(parts[0].Trim().ToLowerInvariant(), parts[1].Trim().ToLowerInvariant());
            }

            return new CalcFieldRef(null, rawField.ToLowerInvariant());
        }

        private static object? ExtractJsonScalar(JsonNode node, string path, List<CalcValidationIssue> errors)
        {
            if (node is not JsonValue jv)
            {
                errors.Add(new CalcValidationIssue(path, "Literal value must be a JSON string, number, or boolean."));
                return null;
            }

            var el = jv.GetValue<JsonElement>();
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString() ?? "",
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => el.TryGetInt32(out var i)
                    ? (object)i
                    : el.TryGetDecimal(out var dec)
                        ? dec
                        : el.GetDouble(),
                _ => ReportInvalidScalar(path, errors)
            };
        }

        private static object? ReportInvalidScalar(string path, List<CalcValidationIssue> errors)
        {
            errors.Add(new CalcValidationIssue(path, "Literal value must be a JSON string, number, or boolean."));
            return null;
        }

        internal static string? NormalizeConditionOperator(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var key = raw.Trim().ToLowerInvariant().Replace(" ", "_").Replace("-", "_");
            return key switch
            {
                "equal" or "eq" or "=" or "==" => "Equal",
                "not_equal" or "notequal" or "ne" or "!=" or "<>" => "NotEqual",
                "greater_than" or "greaterthan" or "gt" or ">" => "GreaterThan",
                "greater_equal" or "greaterequal" or "greater_than_or_equal" or "ge" or ">=" => "GreaterEqual",
                "less_than" or "lessthan" or "lt" or "<" => "LessThan",
                "less_equal" or "lessequal" or "less_than_or_equal" or "le" or "<=" => "LessEqual",
                "contains" => "Contains",
                "does_not_contain" or "doesnotcontain" or "not_contains" or "notcontains" => "DoesNotContain",
                "begins_with" or "beginswith" or "starts_with" or "startswith" => "BeginsWith",
                "does_not_begin_with" or "doesnotbeginwith" or "not_begins_with" => "DoesNotBeginWith",
                "ends_with" or "endswith" => "EndsWith",
                "does_not_end_with" or "doesnotendwith" or "not_ends_with" => "DoesNotEndWith",
                "null" or "is_null" or "isnull" or "does_not_contain_data" => "Null",
                "not_null" or "is_not_null" or "isnotnull" or "contains_data" => "NotNull",
                _ => null
            };
        }

        internal static string? NormalizeFunctionName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var key = raw.Trim().ToLowerInvariant().Replace("_", "").Replace("-", "");
            return key switch
            {
                "concat" => "Concat",
                "trimleft" => "TrimLeft",
                "trimright" => "TrimRight",
                "now" => "Now",
                "addhours" => "AddHours",
                "adddays" => "AddDays",
                "addweeks" => "AddWeeks",
                "addmonths" => "AddMonths",
                "addyears" => "AddYears",
                "subtracthours" => "SubtractHours",
                "subtractdays" => "SubtractDays",
                "subtractweeks" => "SubtractWeeks",
                "subtractmonths" => "SubtractMonths",
                "subtractyears" => "SubtractYears",
                "diffinminutes" => "DiffInMinutes",
                "diffinhours" => "DiffInHours",
                "diffindays" => "DiffInDays",
                "diffinmonths" => "DiffInMonths",
                "diffinyears" => "DiffInYears",
                _ => null
            };
        }

        internal static string? NormalizeArithmeticOperator(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return raw.Trim().ToLowerInvariant() switch
            {
                "add" or "+" => "Add",
                "subtract" or "sub" or "-" => "Subtract",
                "multiply" or "mul" or "*" => "Multiply",
                "divide" or "div" or "/" => "Divide",
                "negate" or "neg" => "Negate",
                _ => null
            };
        }
    }

    internal sealed record CalcValidationIssue(string Path, string Message, bool IsWarning = false);

    internal sealed record CalcFieldRef(string? Lookup, string Field)
    {
        public string Display => string.IsNullOrEmpty(Lookup) ? Field : $"{Lookup}.{Field}";
    }

    internal sealed class CalcBranchDef
    {
        public bool IsElse { get; set; }
        public string Logic { get; set; } = "and";
        public List<CalcConditionDef> Conditions { get; } = new();
        public CalcExpr? Value { get; set; }
    }

    internal sealed class CalcConditionDef
    {
        public CalcFieldRef? Field { get; set; }
        public string Operator { get; set; } = "";
        public bool HasValue { get; set; }
        public object? Value { get; set; }
        public CalcFieldRef? ValueField { get; set; }
        public string Path { get; set; } = "";
    }

    internal abstract record CalcExpr(string Path);
    internal sealed record CalcFieldExpr(CalcFieldRef Field, string Path) : CalcExpr(Path);
    internal sealed record CalcLiteralExpr(object Value, string Path) : CalcExpr(Path);
    internal sealed record CalcFunctionExpr(string Name, IReadOnlyList<CalcExpr> Args, string Path) : CalcExpr(Path);
    internal sealed record CalcBinaryOpExpr(string Operator, CalcExpr Left, CalcExpr Right, string Path) : CalcExpr(Path);

    // ── Validated IR consumed by CalculatedColumnXamlCompiler ──

    internal enum CalcValueKind
    {
        String,
        Integer,
        Decimal,
        Money,
        Boolean,
        DateTime,
        Picklist
    }

    internal sealed class ValidatedCalculatedFormula
    {
        public required string EntityLogicalName { get; init; }
        public required string AttributeLogicalName { get; init; }
        public required CalcValueKind OutputKind { get; init; }
        public string? OutputDateTimeBehavior { get; init; }
        public required List<ValidatedCalcBranch> Branches { get; init; }
    }

    internal sealed class ValidatedCalcBranch
    {
        public bool IsElse { get; init; }
        public string LogicalOperator { get; init; } = "And"; // "And" | "Or"
        public List<ValidatedCalcCondition> Conditions { get; } = new();
        public required ValidatedCalcExpr Value { get; init; }
    }

    internal sealed record ValidatedFieldAccess(string EntityName, string AttributeName, string? RelatedLookupName)
    {
        public bool IsRelated => !string.IsNullOrEmpty(RelatedLookupName);
        public string EntityExpression => IsRelated
            ? $"[InputEntities(\"related_{RelatedLookupName}#{EntityName}\")]"
            : "[InputEntities(\"primaryEntity\")]";
    }

    internal sealed class ValidatedCalcCondition
    {
        public required ValidatedFieldAccess LeftField { get; init; }
        public required string Operator { get; init; } // Equal, NotEqual, Contains, Null, NotNull, etc.
        public ValidatedFieldAccess? RightField { get; init; }
        public ValidatedCalcLiteral? RightLiteral { get; init; }
    }

    internal sealed record ValidatedCalcLiteral(CalcValueKind Kind, string FormattedValue, bool IsNegative = false, string? AbsoluteFormattedValue = null);

    internal abstract record ValidatedCalcExpr;
    internal sealed record ValidatedFieldExpr(ValidatedFieldAccess Field) : ValidatedCalcExpr;
    internal sealed record ValidatedLiteralExpr(ValidatedCalcLiteral Literal) : ValidatedCalcExpr;
    internal sealed record ValidatedNowExpr() : ValidatedCalcExpr;
    internal sealed record ValidatedFunctionExpr(string OperatorName, IReadOnlyList<ValidatedCalcExpr> Args) : ValidatedCalcExpr;
    internal sealed record ValidatedBinaryOpExpr(string OperatorName, ValidatedCalcExpr Left, ValidatedCalcExpr Right) : ValidatedCalcExpr;
}
