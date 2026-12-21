#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula
{
    /// <summary>
    /// Structured JSON definition for a Dataverse Rollup Column (SourceType = 2).
    /// Maps cleanly to the 3 Rollup XAML Sequences: Source (hierarchy + source_filter),
    /// Target (1:N relationship + related_filter), and Aggregate (Count/Sum/Average/Minimum/Maximum).
    /// </summary>
    internal sealed class RollupColumnDefinition
    {
        public bool UseHierarchy { get; set; }
        public string? HierarchyRelationship { get; set; }
        public RollupFilterDef? SourceFilter { get; set; }
        public string? RelatedEntity { get; set; }
        public string? Relationship { get; set; }
        public RollupFilterDef? RelatedFilter { get; set; }
        public RollupAggregateDef? Aggregate { get; set; }

        public static RollupColumnDefinition Parse(JsonNode? node, out List<CalcValidationIssue> errors)
        {
            errors = new List<CalcValidationIssue>();
            var def = new RollupColumnDefinition();

            if (node == null)
            {
                errors.Add(new CalcValidationIssue("rollup_definition", "rollup_definition must be a JSON object."));
                return def;
            }

            if (node is JsonValue jv && jv.TryGetValue<string>(out var rawJson))
            {
                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    errors.Add(new CalcValidationIssue("rollup_definition", "rollup_definition cannot be empty."));
                    return def;
                }
                try
                {
                    node = JsonNode.Parse(rawJson);
                }
                catch (JsonException ex)
                {
                    errors.Add(new CalcValidationIssue("rollup_definition", $"rollup_definition is not valid JSON: {ex.Message}"));
                    return def;
                }
            }

            if (node is not JsonObject root)
            {
                errors.Add(new CalcValidationIssue("rollup_definition", "rollup_definition must be a JSON object."));
                return def;
            }

            foreach (var kv in root)
            {
                if (kv.Key is not ("use_hierarchy" or "hierarchy_relationship" or "source_filter" or
                                   "related_entity" or "relationship" or "related_filter" or "aggregate"))
                {
                    errors.Add(new CalcValidationIssue(kv.Key,
                        $"Unknown property '{kv.Key}' on rollup_definition. Expected: use_hierarchy, hierarchy_relationship, source_filter, related_entity, relationship, related_filter, aggregate."));
                }
            }

            if (root.TryGetPropertyValue("use_hierarchy", out var hierNode) && hierNode != null)
            {
                if (hierNode is JsonValue hv && hv.TryGetValue<bool>(out var b))
                    def.UseHierarchy = b;
                else
                    errors.Add(new CalcValidationIssue("use_hierarchy", "'use_hierarchy' must be a boolean."));
            }

            if (root.TryGetPropertyValue("hierarchy_relationship", out var hRelNode) && hRelNode != null)
            {
                if (hRelNode is JsonValue hrv && hrv.TryGetValue<string>(out var hrs) && !string.IsNullOrWhiteSpace(hrs))
                {
                    def.HierarchyRelationship = hrs.Trim();
                    def.UseHierarchy = true;
                }
                else
                {
                    errors.Add(new CalcValidationIssue("hierarchy_relationship", "'hierarchy_relationship' must be a non-empty string."));
                }
            }

            if (root.TryGetPropertyValue("source_filter", out var sfNode) && sfNode != null)
                def.SourceFilter = ParseFilter(sfNode, "source_filter", errors);

            if (root.TryGetPropertyValue("related_entity", out var relEntNode) && relEntNode != null)
            {
                if (relEntNode is JsonValue rev && rev.TryGetValue<string>(out var res))
                {
                    if (!string.IsNullOrWhiteSpace(res))
                        def.RelatedEntity = res.Trim().ToLowerInvariant();
                }
                else
                {
                    errors.Add(new CalcValidationIssue("related_entity", "'related_entity' must be a string."));
                }
            }

            if (root.TryGetPropertyValue("relationship", out var relNode) && relNode != null)
            {
                if (relNode is JsonValue rv && rv.TryGetValue<string>(out var rs))
                {
                    if (!string.IsNullOrWhiteSpace(rs))
                        def.Relationship = rs.Trim();
                }
                else
                {
                    errors.Add(new CalcValidationIssue("relationship", "'relationship' must be a string."));
                }
            }

            if (root.TryGetPropertyValue("related_filter", out var rfNode) && rfNode != null)
                def.RelatedFilter = ParseFilter(rfNode, "related_filter", errors);

            if (!root.TryGetPropertyValue("aggregate", out var aggNode) || aggNode == null)
            {
                errors.Add(new CalcValidationIssue("aggregate", "'aggregate' is required (e.g. {\"function\":\"sum\",\"field\":\"creditlimit\"})."));
            }
            else
            {
                def.Aggregate = ParseAggregate(aggNode, "aggregate", errors);
            }

            return def;
        }

        private static RollupFilterDef? ParseFilter(JsonNode node, string path, List<CalcValidationIssue> errors)
        {
            if (node is not JsonObject obj)
            {
                errors.Add(new CalcValidationIssue(path, $"'{path}' must be a JSON object with 'conditions' and optional 'logic'."));
                return null;
            }

            var filter = new RollupFilterDef();
            foreach (var kv in obj)
            {
                if (kv.Key is not ("logic" or "conditions"))
                    errors.Add(new CalcValidationIssue($"{path}.{kv.Key}", $"Unknown filter property '{kv.Key}'. Expected 'logic' or 'conditions'."));
            }

            if (obj.TryGetPropertyValue("logic", out var logicNode) && logicNode != null)
            {
                var logicRaw = logicNode is JsonValue lv && lv.TryGetValue<string>(out var ls) ? ls.Trim().ToLowerInvariant() : null;
                if (logicRaw is "and" or "or")
                    filter.Logic = logicRaw;
                else
                    errors.Add(new CalcValidationIssue($"{path}.logic", "'logic' must be 'and' or 'or'."));
            }

            if (!obj.TryGetPropertyValue("conditions", out var condsNode) || condsNode == null)
            {
                errors.Add(new CalcValidationIssue($"{path}.conditions", $"'{path}.conditions' is required and must be a non-empty array."));
                return filter;
            }

            if (condsNode is not JsonArray arr || arr.Count == 0)
            {
                errors.Add(new CalcValidationIssue($"{path}.conditions", $"'{path}.conditions' must be a non-empty JSON array."));
                return filter;
            }

            for (var i = 0; i < arr.Count; i++)
            {
                var cPath = $"{path}.conditions[{i}]";
                if (arr[i] is not JsonObject cObj)
                {
                    errors.Add(new CalcValidationIssue(cPath, "Each filter condition must be a JSON object."));
                    continue;
                }

                foreach (var kv in cObj)
                {
                    if (kv.Key is not ("field" or "operator" or "value" or "value_field"))
                        errors.Add(new CalcValidationIssue($"{cPath}.{kv.Key}", $"Unknown condition property '{kv.Key}'. Expected 'field', 'operator', 'value', or 'value_field'."));
                }

                var field = cObj.TryGetPropertyValue("field", out var fNode) && fNode is JsonValue fv && fv.TryGetValue<string>(out var fs)
                    ? fs.Trim().ToLowerInvariant()
                    : "";
                if (string.IsNullOrWhiteSpace(field))
                    errors.Add(new CalcValidationIssue($"{cPath}.field", "'field' is required and must be a non-empty string."));
                else if (field.Contains('.'))
                    errors.Add(new CalcValidationIssue($"{cPath}.field", $"Rollup filter field '{field}' must be a column on the filtered entity (dot-traversal is not supported in Rollup filters)."));

                var opRaw = cObj.TryGetPropertyValue("operator", out var opNode) && opNode is JsonValue ov && ov.TryGetValue<string>(out var os)
                    ? os.Trim()
                    : "";
                var opNorm = CalculatedColumnDefinition.NormalizeConditionOperator(opRaw);
                if (opNorm == null)
                {
                    errors.Add(new CalcValidationIssue($"{cPath}.operator",
                        $"Invalid or missing operator '{opRaw}'. Supported: equal, not_equal, greater_than, greater_equal, less_than, less_equal, contains, does_not_contain, begins_with, does_not_begin_with, ends_with, does_not_end_with, null, not_null."));
                }

                var hasValue = cObj.TryGetPropertyValue("value", out var valNode) && valNode != null;
                object? scalarVal = null;
                if (hasValue)
                    scalarVal = ExtractScalar(valNode!, $"{cPath}.value", errors);

                string? valueField = null;
                if (cObj.TryGetPropertyValue("value_field", out var vfNode) && vfNode != null)
                {
                    if (vfNode is JsonValue vfv && vfv.TryGetValue<string>(out var vfs) && !string.IsNullOrWhiteSpace(vfs))
                        valueField = vfs.Trim().ToLowerInvariant();
                    else
                        errors.Add(new CalcValidationIssue($"{cPath}.value_field", "'value_field' must be a non-empty string."));
                }

                filter.Conditions.Add(new RollupConditionDef
                {
                    Field = field,
                    Operator = opNorm ?? opRaw,
                    HasValue = hasValue,
                    Value = scalarVal,
                    ValueField = valueField,
                    Path = cPath
                });
            }

            return filter;
        }

        private static RollupAggregateDef? ParseAggregate(JsonNode node, string path, List<CalcValidationIssue> errors)
        {
            if (node is not JsonObject obj)
            {
                errors.Add(new CalcValidationIssue(path, "'aggregate' must be a JSON object with 'function' and optional 'field'."));
                return null;
            }

            foreach (var kv in obj)
            {
                if (kv.Key is not ("function" or "field"))
                    errors.Add(new CalcValidationIssue($"{path}.{kv.Key}", $"Unknown aggregate property '{kv.Key}'. Expected 'function' and 'field'."));
            }

            var fnRaw = obj.TryGetPropertyValue("function", out var fnNode) && fnNode is JsonValue fv && fv.TryGetValue<string>(out var fs)
                ? fs.Trim()
                : "";
            var fnNorm = NormalizeAggregateFunction(fnRaw);
            if (fnNorm == null)
            {
                errors.Add(new CalcValidationIssue($"{path}.function",
                    $"Invalid or missing aggregate function '{fnRaw}'. Supported: count, sum, avg (average), min (minimum), max (maximum)."));
            }

            string? field = null;
            if (obj.TryGetPropertyValue("field", out var fldNode) && fldNode != null)
            {
                if (fldNode is JsonValue flv && flv.TryGetValue<string>(out var fls))
                {
                    if (!string.IsNullOrWhiteSpace(fls))
                        field = fls.Trim().ToLowerInvariant();
                }
                else
                {
                    errors.Add(new CalcValidationIssue($"{path}.field", "'field' must be a string."));
                }
            }

            return new RollupAggregateDef
            {
                OperatorName = fnNorm ?? fnRaw,
                Field = field
            };
        }

        internal static string? NormalizeAggregateFunction(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return raw.Trim().ToLowerInvariant() switch
            {
                "count" => "Count",
                "sum" => "Sum",
                "avg" or "average" => "Average",
                "min" or "minimum" => "Minimum",
                "max" or "maximum" => "Maximum",
                _ => null
            };
        }

        private static object? ExtractScalar(JsonNode node, string path, List<CalcValidationIssue> errors)
        {
            if (node is not JsonValue jv)
            {
                errors.Add(new CalcValidationIssue(path, "Filter literal value must be a JSON string, number, or boolean."));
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
            errors.Add(new CalcValidationIssue(path, "Filter literal value must be a JSON string, number, or boolean."));
            return null;
        }
    }

    internal sealed class RollupFilterDef
    {
        public string Logic { get; set; } = "and";
        public List<RollupConditionDef> Conditions { get; } = new();
    }

    internal sealed class RollupConditionDef
    {
        public string Field { get; set; } = "";
        public string Operator { get; set; } = "";
        public bool HasValue { get; set; }
        public object? Value { get; set; }
        public string? ValueField { get; set; }
        public string Path { get; set; } = "";
    }

    internal sealed class RollupAggregateDef
    {
        public string OperatorName { get; set; } = ""; // Count, Sum, Average, Minimum, Maximum
        public string? Field { get; set; }
    }

    // ── Validated IR consumed by RollupColumnXamlCompiler ──

    internal sealed class ValidatedRollupFormula
    {
        public required string SourceEntityLogicalName { get; init; }
        public string? HierarchicalRelationshipName { get; init; } // null -> "[Nothing]"
        public ValidatedRollupFilter? SourceFilter { get; init; }
        public ValidatedRollupRelatedTarget? Related { get; init; }
        public ValidatedRollupFilter? RelatedFilter { get; init; }
        public required string AggregateEntityLogicalName { get; init; }
        public required string AggregateAttributeLogicalName { get; init; }
        public required string AggregateOperator { get; init; } // Count | Sum | Average | Minimum | Maximum
    }

    internal sealed record ValidatedRollupRelatedTarget(string ChildEntity, string LookupAttribute, string RelationshipSchemaName);

    internal sealed class ValidatedRollupFilter
    {
        public string LogicalOperator { get; init; } = "And"; // And | Or
        public List<ValidatedRollupCondition> Conditions { get; } = new();
    }

    internal sealed class ValidatedRollupCondition
    {
        public required string AttributeName { get; init; }
        public required string Operator { get; init; }
        public string? RightAttributeName { get; init; }
        public ValidatedRollupLiteral? RightLiteral { get; init; }
    }

    internal sealed record ValidatedRollupLiteral(
        CalcValueKind Kind,
        string FormattedValue,
        string? OptionSetSubtype = null); // "State" | "Status" | "Picklist"
}
