#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula
{
    /// <summary>
    /// Decompiles Dataverse Rollup Column XAML (SourceType = 2) into a structured AST
    /// and concise human-readable DSL (<see cref="RollupDecompileResult.FormulaText"/>).
    /// </summary>
    internal static class RollupColumnXamlDecompiler
    {
        private static readonly XNamespace NsX = "http://schemas.microsoft.com/winfx/2006/xaml";
        private static readonly Regex RelatedLinkedRegex = new(@"relatedlinked_([^#""\]]+)#([^#""\]]+)#([^#""\]]+)#", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static RollupDecompileResult Decompile(string? xaml)
        {
            var result = new RollupDecompileResult();
            if (string.IsNullOrWhiteSpace(xaml))
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add("Rollup XAML is empty.");
                return result;
            }

            XDocument doc;
            try
            {
                doc = XDocument.Parse(xaml);
            }
            catch (XmlException ex)
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add($"Invalid XML: {ex.Message}");
                return result;
            }

            var ruleSeq = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "Sequence" &&
                                     (e.Attribute("DisplayName")?.Value?.StartsWith("RollupRuleStep", StringComparison.OrdinalIgnoreCase) == true));
            if (ruleSeq == null)
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add("Missing RollupRuleStep Sequence.");
                return result;
            }

            var childSeqs = ruleSeq.Elements().Where(e => e.Name.LocalName == "Sequence").ToList();
            var sourceSeq = childSeqs.FirstOrDefault(e => string.Equals(e.Attribute("DisplayName")?.Value, "Source", StringComparison.OrdinalIgnoreCase));
            var targetSeq = childSeqs.FirstOrDefault(e => string.Equals(e.Attribute("DisplayName")?.Value, "Target", StringComparison.OrdinalIgnoreCase));
            var aggSeq = childSeqs.FirstOrDefault(e => string.Equals(e.Attribute("DisplayName")?.Value, "Aggregate", StringComparison.OrdinalIgnoreCase));

            if (sourceSeq == null || aggSeq == null)
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add("Rollup XAML missing Source or Aggregate Sequence.");
                return result;
            }

            // 1. Source: HierarchicalRelationshipName + optional Source Filter
            var hierVar = sourceSeq.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "Variable" &&
                                     string.Equals(e.Attribute("Name")?.Value, "HierarchicalRelationshipName", StringComparison.OrdinalIgnoreCase));
            var hierDefault = hierVar?.Attribute("Default")?.Value?.Trim();
            if (!string.IsNullOrWhiteSpace(hierDefault) &&
                !string.Equals(hierDefault, "[Nothing]", StringComparison.OrdinalIgnoreCase))
            {
                result.HierarchicalRelationshipName = hierDefault;
            }
            result.SourceFilter = ParseFilterSequence(sourceSeq, result.ParseIssues);

            // 2. Target: optional relatedlinked_ relationship + optional Related Filter
            if (targetSeq != null)
            {
                var setAttr = targetSeq.Elements().FirstOrDefault(e => e.Name.LocalName == "SetAttributeValue");
                if (setAttr != null)
                {
                    var entityExpr = setAttr.Attribute("Entity")?.Value ?? "";
                    var m = RelatedLinkedRegex.Match(entityExpr);
                    if (m.Success)
                    {
                        result.RelationshipSchemaName = m.Groups[1].Value;
                        result.RelatedLookupAttribute = m.Groups[2].Value;
                        result.RelatedEntity = m.Groups[3].Value;
                    }
                    else
                    {
                        result.RelatedEntity = setAttr.Attribute("EntityName")?.Value?.Trim();
                        var disp = setAttr.Attribute("DisplayName")?.Value ?? "";
                        var parts = disp.Split('.');
                        if (parts.Length == 3)
                        {
                            result.RelatedEntity ??= parts[0];
                            result.RelatedLookupAttribute = parts[1];
                            result.RelationshipSchemaName = parts[2];
                        }
                    }
                }
                result.TargetFilter = ParseFilterSequence(targetSeq, result.ParseIssues);
            }

            // 3. Aggregate: 1 GetEntityProperty + 1 EvaluateExpression (Count/Sum/Average/Minimum/Maximum)
            var aggProp = aggSeq.Elements().FirstOrDefault(e => e.Name.LocalName == "GetEntityProperty");
            var aggExpr = aggSeq.Elements().FirstOrDefault(e =>
                e.Name.LocalName == "ActivityReference" &&
                (e.Attribute("AssemblyQualifiedName")?.Value?.Contains("EvaluateExpression", StringComparison.Ordinal) == true));

            if (aggProp == null || aggExpr == null)
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add("Aggregate Sequence missing GetEntityProperty or EvaluateExpression.");
                return result;
            }

            result.AggregateEntity = aggProp.Attribute("EntityName")?.Value?.Trim();
            result.AggregateAttribute = aggProp.Attribute("Attribute")?.Value?.Trim();
            result.AggregateOperator = GetArgumentValue(aggExpr, "ExpressionOperator")?.Trim();

            if (string.IsNullOrWhiteSpace(result.AggregateAttribute) || string.IsNullOrWhiteSpace(result.AggregateOperator))
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add("Aggregate missing Attribute or ExpressionOperator.");
                return result;
            }

            result.FormulaText = RenderFormulaText(result);
            result.ParseStatus = result.ParseIssues.Count == 0 ? "complete" : "partial";
            return result;
        }

        private static DecompiledCondNode? ParseFilterSequence(XElement seq, List<string> issues)
        {
            var valueVars = new Dictionary<string, DecompiledExpr>(StringComparer.Ordinal);
            var boolVars = new Dictionary<string, DecompiledCondNode>(StringComparer.Ordinal);
            string? lastBoolVar = null;

            foreach (var child in seq.Elements())
            {
                var local = child.Name.LocalName;
                if (local == "GetEntityProperty")
                {
                    var outVar = UnwrapBracket(child.Attribute("Value")?.Value);
                    var attr = child.Attribute("Attribute")?.Value?.Trim();
                    var ent = child.Attribute("EntityName")?.Value?.Trim();
                    if (outVar != null && !string.IsNullOrWhiteSpace(attr))
                        valueVars[outVar] = new DecompiledFieldExpr(null, ent, attr);
                    continue;
                }

                if (local != "ActivityReference")
                    continue;

                var aqn = child.Attribute("AssemblyQualifiedName")?.Value ?? "";
                if (aqn.Contains("EvaluateExpression", StringComparison.Ordinal))
                {
                    var op = GetArgumentValue(child, "ExpressionOperator")?.Trim() ?? "";
                    var outVar = UnwrapBracket(GetArgumentValue(child, "Result"));
                    var paramsRaw = GetArgumentValue(child, "Parameters") ?? "";
                    if (op == "CreateCrmType" && outVar != null)
                    {
                        var items = CalculatedColumnXamlDecompiler.SplitVbArrayItems(paramsRaw);
                        if (items.Count >= 2)
                        {
                            var typeToken = items[0];
                            var dotIdx = typeToken.LastIndexOf('.');
                            var propType = dotIdx >= 0 ? typeToken[(dotIdx + 1)..] : typeToken;
                            var valStr = UnquoteVbString(items[1]);
                            valueVars[outVar] = new DecompiledLiteralExpr(propType, valStr);
                        }
                        else
                        {
                            issues.Add($"Unexpected CreateCrmType parameters '{paramsRaw}'.");
                        }
                    }
                }
                else if (aqn.Contains("EvaluateCondition", StringComparison.Ordinal))
                {
                    var op = GetArgumentValue(child, "ConditionOperator")?.Trim() ?? "";
                    var operandVar = UnwrapBracket(GetArgumentValue(child, "Operand"));
                    var outVar = UnwrapBracket(GetArgumentValue(child, "Result"));
                    var paramsEl = GetArgumentElement(child, "Parameters");

                    if (operandVar == null || outVar == null || !valueVars.TryGetValue(operandVar, out var lhs))
                    {
                        issues.Add($"Rollup EvaluateCondition '{op}' unresolved operand '{operandVar}'.");
                        continue;
                    }

                    DecompiledExpr? rhs = null;
                    if (paramsEl != null && paramsEl.Name.LocalName != "Null")
                    {
                        var pItems = CalculatedColumnXamlDecompiler.SplitVbArrayItems(paramsEl.Value);
                        if (pItems.Count >= 1)
                        {
                            if (valueVars.TryGetValue(pItems[0], out var resolvedRhs))
                                rhs = resolvedRhs;
                            else
                                issues.Add($"Rollup EvaluateCondition '{op}' unresolved parameter '{pItems[0]}'.");
                        }
                    }

                    boolVars[outVar] = new DecompiledCondAtom(lhs, op, rhs);
                    lastBoolVar = outVar;
                }
                else if (aqn.Contains("EvaluateLogicalCondition", StringComparison.Ordinal))
                {
                    var op = GetArgumentValue(child, "LogicalOperator")?.Trim() ?? "And";
                    var leftVar = UnwrapBracket(GetArgumentValue(child, "LeftOperand"));
                    var rightVar = UnwrapBracket(GetArgumentValue(child, "RightOperand"));
                    var outVar = UnwrapBracket(GetArgumentValue(child, "Result"));

                    if (leftVar == null || rightVar == null || outVar == null ||
                        !boolVars.TryGetValue(leftVar, out var left) || !boolVars.TryGetValue(rightVar, out var right))
                    {
                        issues.Add($"Rollup EvaluateLogicalCondition '{op}' unresolved operand.");
                        continue;
                    }

                    boolVars[outVar] = new DecompiledCondLogical(op, left, right);
                    lastBoolVar = outVar;
                }
            }

            return lastBoolVar != null && boolVars.TryGetValue(lastBoolVar, out var root) ? root : null;
        }

        private static string RenderFormulaText(RollupDecompileResult r)
        {
            var sb = new StringBuilder();
            var fnDisplay = (r.AggregateOperator ?? "").ToUpperInvariant();
            var targetExpr = string.IsNullOrWhiteSpace(r.AggregateEntity)
                ? r.AggregateAttribute
                : $"{r.AggregateEntity}.{r.AggregateAttribute}";
            sb.Append($"{fnDisplay}({targetExpr}");

            if (!string.IsNullOrWhiteSpace(r.RelationshipSchemaName))
                sb.Append($" via {r.RelationshipSchemaName}");

            if (!string.IsNullOrWhiteSpace(r.HierarchicalRelationshipName))
                sb.Append($" [HIERARCHY {r.HierarchicalRelationshipName}]");

            if (r.SourceFilter != null)
                sb.Append($" SOURCE WHERE {RenderCond(r.SourceFilter, null)}");

            if (r.TargetFilter != null)
                sb.Append(r.SourceFilter != null
                    ? $" TARGET WHERE {RenderCond(r.TargetFilter, null)}"
                    : $" WHERE {RenderCond(r.TargetFilter, null)}");

            sb.Append(')');
            return sb.ToString();
        }

        private static string RenderCond(DecompiledCondNode node, string? parentLogic)
        {
            switch (node)
            {
                case DecompiledCondAtom a:
                {
                    var lhs = RenderLeaf(a.Left);
                    return a.Operator switch
                    {
                        "Equal" => $"{lhs} = {RenderLeaf(a.Right)}",
                        "NotEqual" => $"{lhs} != {RenderLeaf(a.Right)}",
                        "GreaterThan" => $"{lhs} > {RenderLeaf(a.Right)}",
                        "GreaterEqual" => $"{lhs} >= {RenderLeaf(a.Right)}",
                        "LessThan" => $"{lhs} < {RenderLeaf(a.Right)}",
                        "LessEqual" => $"{lhs} <= {RenderLeaf(a.Right)}",
                        "Contains" => $"{lhs} CONTAINS {RenderLeaf(a.Right)}",
                        "DoesNotContain" => $"{lhs} DOES NOT CONTAIN {RenderLeaf(a.Right)}",
                        "BeginsWith" => $"{lhs} BEGINS WITH {RenderLeaf(a.Right)}",
                        "DoesNotBeginWith" => $"{lhs} DOES NOT BEGIN WITH {RenderLeaf(a.Right)}",
                        "EndsWith" => $"{lhs} ENDS WITH {RenderLeaf(a.Right)}",
                        "DoesNotEndWith" => $"{lhs} DOES NOT END WITH {RenderLeaf(a.Right)}",
                        "Null" => $"{lhs} DOES NOT CONTAIN DATA",
                        "NotNull" => $"{lhs} CONTAINS DATA",
                        _ => $"{lhs} {a.Operator} {RenderLeaf(a.Right)}"
                    };
                }
                case DecompiledCondLogical l:
                {
                    var op = l.LogicalOperator.ToUpperInvariant();
                    var text = $"{RenderCond(l.Left, op)} {op} {RenderCond(l.Right, op)}";
                    if (parentLogic != null && !string.Equals(parentLogic, op, StringComparison.Ordinal))
                        return $"({text})";
                    return text;
                }
                default:
                    return "?";
            }
        }

        private static string RenderLeaf(DecompiledExpr? expr) => expr switch
        {
            DecompiledFieldExpr f => f.AttributeName,
            DecompiledLiteralExpr lit => lit.RawType switch
            {
                "String" => "\"" + lit.Value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
                "Boolean" => lit.Value is "1" or "true" or "True" ? "true" : "false",
                _ => lit.Value
            },
            _ => "?"
        };

        private static XElement? GetArgumentElement(XElement activityRef, string key)
        {
            var args = activityRef.Elements().FirstOrDefault(e => e.Name.LocalName == "ActivityReference.Arguments");
            return args?.Elements().FirstOrDefault(e => e.Attribute(NsX + "Key")?.Value == key);
        }

        private static string? GetArgumentValue(XElement activityRef, string key) => GetArgumentElement(activityRef, key)?.Value;

        private static string? UnwrapBracket(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var s = raw.Trim();
            if (s.StartsWith('[') && s.EndsWith(']') && s.Length >= 2)
                return s[1..^1].Trim();
            return s;
        }

        private static string UnquoteVbString(string token)
        {
            var s = token.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
                return s[1..^1].Replace("\"\"", "\"");
            return s;
        }
    }

    internal sealed class RollupDecompileResult
    {
        public string ParseStatus { get; set; } = "error";
        public string? HierarchicalRelationshipName { get; set; }
        public string? RelatedEntity { get; set; }
        public string? RelatedLookupAttribute { get; set; }
        public string? RelationshipSchemaName { get; set; }
        public DecompiledCondNode? SourceFilter { get; set; }
        public DecompiledCondNode? TargetFilter { get; set; }
        public string? AggregateEntity { get; set; }
        public string? AggregateAttribute { get; set; }
        public string? AggregateOperator { get; set; }
        public string FormulaText { get; set; } = "";
        public List<string> ParseIssues { get; } = new();
    }
}
