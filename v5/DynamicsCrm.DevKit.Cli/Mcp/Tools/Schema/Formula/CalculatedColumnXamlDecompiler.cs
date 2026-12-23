#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula
{
    /// <summary>
    /// Decompiles Dataverse Calculated Column XAML (SourceType = 1) into a structured AST
    /// and a concise human-readable DSL (<see cref="CalculatedDecompileResult.FormulaText"/>).
    /// Supports both UI-generated and compiler-generated XAML.
    /// </summary>
    internal static class CalculatedColumnXamlDecompiler
    {
        private static readonly XNamespace NsX = "http://schemas.microsoft.com/winfx/2006/xaml";
        private static readonly Regex RelatedEntityRegex = new(@"related_([a-zA-Z0-9_]+)#([a-zA-Z0-9_]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex NewObjectArrayRegex = new(@"^\[\s*New\s+Object\(\)\s*\{\s*(.*?)\s*\}\s*\]$", RegexOptions.Compiled | RegexOptions.Singleline);

        public static CalculatedDecompileResult Decompile(
            string? xaml,
            DslOptionLabelResolver? labelResolver = null,
            string? primaryEntityName = null)
        {
            var result = new CalculatedDecompileResult();
            if (string.IsNullOrWhiteSpace(xaml))
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add("Formula XAML is empty.");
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

            var condSeq = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "ActivityReference" &&
                                     (e.Attribute("AssemblyQualifiedName")?.Value?.Contains("ConditionSequence", StringComparison.Ordinal) == true));
            if (condSeq == null)
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add("Missing ConditionSequence activity.");
                return result;
            }

            var activitiesCol = FindPropertyElement(condSeq, "Activities");
            if (activitiesCol == null)
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add("Missing ConditionSequence Activities collection.");
                return result;
            }

            // Trace variables in ConditionSequence scope
            var condValueVars = new Dictionary<string, DecompiledExpr>(StringComparer.Ordinal);
            var condBoolVars = new Dictionary<string, DecompiledCondNode>(StringComparer.Ordinal);

            foreach (var child in activitiesCol.Elements())
            {
                var local = child.Name.LocalName;
                if (local == "GetEntityProperty")
                {
                    var outVar = UnwrapBracket(child.Attribute("Value")?.Value);
                    var expr = ParseGetEntityProperty(child);
                    if (outVar != null && expr != null)
                        condValueVars[outVar] = expr;
                    continue;
                }

                if (local != "ActivityReference")
                    continue;

                var aqn = child.Attribute("AssemblyQualifiedName")?.Value ?? "";
                if (aqn.Contains("EvaluateExpression", StringComparison.Ordinal))
                {
                    ParseEvaluateExpression(child, condValueVars, result.ParseIssues);
                }
                else if (aqn.Contains("EvaluateCondition", StringComparison.Ordinal))
                {
                    ParseEvaluateCondition(child, condValueVars, condBoolVars, result.ParseIssues);
                }
                else if (aqn.Contains("EvaluateLogicalCondition", StringComparison.Ordinal))
                {
                    ParseEvaluateLogicalCondition(child, condBoolVars, result.ParseIssues);
                }
                else if (aqn.Contains("ConditionBranch", StringComparison.Ordinal))
                {
                    var condAttr = UnwrapBracket(GetArgumentValue(child, "Condition"));
                    var isUnconditional = string.Equals(condAttr, "True", StringComparison.OrdinalIgnoreCase);
                    DecompiledCondNode? condNode = null;
                    if (!isUnconditional)
                    {
                        if (condAttr != null && condBoolVars.TryGetValue(condAttr, out var resolved))
                            condNode = resolved;
                        else
                            result.ParseIssues.Add($"Unresolved condition variable '{condAttr}'.");
                    }

                    var thenEl = FindPropertyElement(child, "Then");
                    var thenActs = thenEl != null ? FindPropertyElement(thenEl, "Activities") : null;
                    var seq = thenActs?.Elements().FirstOrDefault(e => e.Name.LocalName == "Sequence");
                    if (seq == null)
                    {
                        result.ParseIssues.Add("ConditionBranch missing SetAttributeValue Sequence.");
                        continue;
                    }

                    var (targetAttr, valueExpr) = ParseActionSequence(seq, result.ParseIssues);
                    if (!string.IsNullOrWhiteSpace(targetAttr) && string.IsNullOrWhiteSpace(result.TargetAttribute))
                        result.TargetAttribute = targetAttr;

                    result.Branches.Add(new DecompiledBranch
                    {
                        IsElse = isUnconditional,
                        Condition = condNode,
                        Value = valueExpr
                    });
                }
            }

            if (result.Branches.Count == 0)
            {
                result.ParseStatus = "error";
                result.ParseIssues.Add("No ConditionBranch elements found.");
                return result;
            }

            result.FormulaText = RenderFormulaText(result.Branches, result.TargetAttribute, labelResolver, primaryEntityName);
            result.ParseStatus = result.ParseIssues.Count == 0 ? "complete" : "partial";
            return result;
        }

        private static (string? TargetAttribute, DecompiledExpr? ValueExpr) ParseActionSequence(XElement seq, List<string> issues)
        {
            var vars = new Dictionary<string, DecompiledExpr>(StringComparer.Ordinal);
            string? targetAttr = null;
            DecompiledExpr? assignedExpr = null;

            foreach (var child in seq.Elements())
            {
                var local = child.Name.LocalName;
                if (local == "GetEntityProperty")
                {
                    var outVar = UnwrapBracket(child.Attribute("Value")?.Value);
                    var expr = ParseGetEntityProperty(child);
                    if (outVar != null && expr != null)
                        vars[outVar] = expr;
                }
                else if (local == "ActivityReference")
                {
                    var aqn = child.Attribute("AssemblyQualifiedName")?.Value ?? "";
                    if (aqn.Contains("EvaluateExpression", StringComparison.Ordinal))
                        ParseEvaluateExpression(child, vars, issues);
                }
                else if (local == "SetEntityProperty")
                {
                    targetAttr = child.Attribute("Attribute")?.Value?.Trim();
                    var valVar = UnwrapBracket(child.Attribute("Value")?.Value);
                    if (valVar != null && vars.TryGetValue(valVar, out var resolved))
                        assignedExpr = resolved;
                    else
                        issues.Add($"Unresolved SetEntityProperty value variable '{valVar}'.");
                }
            }

            return (targetAttr, assignedExpr);
        }

        private static DecompiledExpr? ParseGetEntityProperty(XElement el)
        {
            var attr = el.Attribute("Attribute")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(attr)) return null;

            var entityExpr = el.Attribute("Entity")?.Value ?? "";
            var relMatch = RelatedEntityRegex.Match(entityExpr);
            if (relMatch.Success)
            {
                return new DecompiledFieldExpr(relMatch.Groups[1].Value, relMatch.Groups[2].Value, attr);
            }
            return new DecompiledFieldExpr(null, el.Attribute("EntityName")?.Value?.Trim(), attr);
        }

        private static void ParseEvaluateExpression(XElement el, Dictionary<string, DecompiledExpr> vars, List<string> issues)
        {
            var op = GetArgumentValue(el, "ExpressionOperator")?.Trim() ?? "";
            var outVar = UnwrapBracket(GetArgumentValue(el, "Result"));
            var paramsRaw = GetArgumentValue(el, "Parameters") ?? "";

            if (outVar == null)
            {
                issues.Add($"EvaluateExpression '{op}' missing Result variable.");
                return;
            }

            if (op == "SelectFirstNonNull")
            {
                var items = SplitVbArrayItems(paramsRaw);
                if (items.Count >= 1 && vars.TryGetValue(items[0], out var inner))
                    vars[outVar] = inner;
                else
                    issues.Add($"SelectFirstNonNull unresolved parameter '{paramsRaw}'.");
                return;
            }

            if (op == "CreateCrmType")
            {
                var lit = ParseCreateCrmType(paramsRaw, issues);
                if (lit != null)
                    vars[outVar] = lit;
                return;
            }

            if (op == "Now")
            {
                vars[outVar] = new DecompiledFnExpr("NOW", Array.Empty<DecompiledExpr>());
                return;
            }

            var argNames = SplitVbArrayItems(paramsRaw);
            var resolvedArgs = new List<DecompiledExpr>(argNames.Count);
            foreach (var name in argNames)
            {
                if (vars.TryGetValue(name, out var argExpr))
                    resolvedArgs.Add(argExpr);
                else
                    issues.Add($"EvaluateExpression '{op}' unresolved argument '{name}'.");
            }

            if (op is "Add" or "Subtract" or "Multiply" or "Divide")
            {
                if (resolvedArgs.Count != 2)
                {
                    issues.Add($"Arithmetic operator '{op}' expected 2 operands, got {resolvedArgs.Count}.");
                    return;
                }
                // Collapse Subtract(0, positiveNumber) back to negative literal (Dataverse UI pattern for -1.25 / -1)
                if (op == "Subtract" &&
                    resolvedArgs[0] is DecompiledLiteralExpr { RawType: "Integer", Value: "0" } &&
                    resolvedArgs[1] is DecompiledLiteralExpr { RawType: "Integer" or "Decimal" or "Money" } posLit &&
                    !posLit.Value.StartsWith('-'))
                {
                    vars[outVar] = new DecompiledLiteralExpr(posLit.RawType, "-" + posLit.Value);
                    return;
                }

                vars[outVar] = new DecompiledBinOpExpr(op, resolvedArgs[0], resolvedArgs[1]);
                return;
            }

            // All 16 remaining built-in functions (Concat, TrimLeft, TrimRight, Add*, Subtract*, DiffIn*)
            vars[outVar] = new DecompiledFnExpr(op.ToUpperInvariant(), resolvedArgs);
        }

        private static DecompiledLiteralExpr? ParseCreateCrmType(string paramsRaw, List<string> issues)
        {
            var items = SplitVbArrayItems(paramsRaw);
            if (items.Count < 2)
            {
                issues.Add($"CreateCrmType unexpected parameters: '{paramsRaw}'.");
                return null;
            }

            var typeToken = items[0];
            var dotIdx = typeToken.LastIndexOf('.');
            var propType = dotIdx >= 0 ? typeToken[(dotIdx + 1)..] : typeToken;
            var valStr = UnquoteVbString(items[1]);
            return new DecompiledLiteralExpr(propType, valStr);
        }

        private static void ParseEvaluateCondition(
            XElement el,
            Dictionary<string, DecompiledExpr> valueVars,
            Dictionary<string, DecompiledCondNode> boolVars,
            List<string> issues)
        {
            var op = GetArgumentValue(el, "ConditionOperator")?.Trim() ?? "";
            var operandVar = UnwrapBracket(GetArgumentValue(el, "Operand"));
            var outVar = UnwrapBracket(GetArgumentValue(el, "Result"));
            var paramsEl = GetArgumentElement(el, "Parameters");

            if (operandVar == null || outVar == null)
            {
                issues.Add($"EvaluateCondition '{op}' missing Operand or Result.");
                return;
            }

            if (!valueVars.TryGetValue(operandVar, out var lhs))
            {
                issues.Add($"EvaluateCondition '{op}' unresolved Operand '{operandVar}'.");
                return;
            }

            DecompiledExpr? rhs = null;
            if (paramsEl != null && paramsEl.Name.LocalName != "Null")
            {
                var pItems = SplitVbArrayItems(paramsEl.Value);
                if (pItems.Count >= 1)
                {
                    if (valueVars.TryGetValue(pItems[0], out var resolvedRhs))
                        rhs = resolvedRhs;
                    else
                        issues.Add($"EvaluateCondition '{op}' unresolved parameter '{pItems[0]}'.");
                }
            }

            boolVars[outVar] = new DecompiledCondAtom(lhs, op, rhs);
        }

        private static void ParseEvaluateLogicalCondition(
            XElement el,
            Dictionary<string, DecompiledCondNode> boolVars,
            List<string> issues)
        {
            var op = GetArgumentValue(el, "LogicalOperator")?.Trim() ?? "And";
            var leftVar = UnwrapBracket(GetArgumentValue(el, "LeftOperand"));
            var rightVar = UnwrapBracket(GetArgumentValue(el, "RightOperand"));
            var outVar = UnwrapBracket(GetArgumentValue(el, "Result"));

            if (leftVar == null || rightVar == null || outVar == null)
            {
                issues.Add($"EvaluateLogicalCondition '{op}' missing operands/result.");
                return;
            }

            if (!boolVars.TryGetValue(leftVar, out var left) || !boolVars.TryGetValue(rightVar, out var right))
            {
                issues.Add($"EvaluateLogicalCondition '{op}' unresolved operand '{leftVar}' or '{rightVar}'.");
                return;
            }

            boolVars[outVar] = new DecompiledCondLogical(op, left, right);
        }

        private static string RenderFormulaText(
            List<DecompiledBranch> branches,
            string? targetAttribute,
            DslOptionLabelResolver? labelResolver,
            string? primaryEntityName)
        {
            // Single unconditional branch (no IF)
            if (branches.Count == 1 && branches[0].IsElse)
                return RenderBranchValue(branches[0].Value, targetAttribute, labelResolver, primaryEntityName);

            var sb = new StringBuilder();
            for (var i = 0; i < branches.Count; i++)
            {
                var b = branches[i];
                if (i > 0) sb.Append('\n');
                if (b.IsElse)
                {
                    sb.Append("ELSE ");
                    sb.Append(RenderBranchValue(b.Value, targetAttribute, labelResolver, primaryEntityName));
                }
                else
                {
                    sb.Append(i == 0 ? "IF " : "ELSE IF ");
                    sb.Append(RenderCond(b.Condition, parentLogic: null, labelResolver, primaryEntityName));
                    sb.Append(" THEN ");
                    sb.Append(RenderBranchValue(b.Value, targetAttribute, labelResolver, primaryEntityName));
                }
            }
            return sb.ToString();
        }

        private static string RenderBranchValue(
            DecompiledExpr? value,
            string? targetAttribute,
            DslOptionLabelResolver? labelResolver,
            string? primaryEntityName)
        {
            if (value is DecompiledLiteralExpr lit &&
                labelResolver != null &&
                !string.IsNullOrWhiteSpace(primaryEntityName) &&
                !string.IsNullOrWhiteSpace(targetAttribute))
            {
                var formatted = labelResolver.TryFormatAttributeValue(primaryEntityName, targetAttribute, lit.Value);
                if (!string.IsNullOrWhiteSpace(formatted))
                    return formatted;
            }
            return RenderExpr(value, parentPrec: 0);
        }

        private static string RenderCond(
            DecompiledCondNode? node,
            string? parentLogic,
            DslOptionLabelResolver? labelResolver,
            string? primaryEntityName)
        {
            if (node == null) return "?";
            switch (node)
            {
                case DecompiledCondAtom a:
                {
                    var lhs = RenderCondOperand(a.Left, a.Right, labelResolver, primaryEntityName);
                    var rhs = RenderCondOperand(a.Right, a.Left, labelResolver, primaryEntityName);
                    return a.Operator switch
                    {
                        "Equal" => $"{lhs} = {rhs}",
                        "NotEqual" => $"{lhs} != {rhs}",
                        "GreaterThan" => $"{lhs} > {rhs}",
                        "GreaterEqual" => $"{lhs} >= {rhs}",
                        "LessThan" => $"{lhs} < {rhs}",
                        "LessEqual" => $"{lhs} <= {rhs}",
                        "Contains" => $"{lhs} CONTAINS {rhs}",
                        "DoesNotContain" => $"{lhs} DOES NOT CONTAIN {rhs}",
                        "BeginsWith" => $"{lhs} BEGINS WITH {rhs}",
                        "DoesNotBeginWith" => $"{lhs} DOES NOT BEGIN WITH {rhs}",
                        "EndsWith" => $"{lhs} ENDS WITH {rhs}",
                        "DoesNotEndWith" => $"{lhs} DOES NOT END WITH {rhs}",
                        "Null" => $"{lhs} DOES NOT CONTAIN DATA",
                        "NotNull" => $"{lhs} CONTAINS DATA",
                        _ => $"{lhs} {a.Operator} {rhs}"
                    };
                }
                case DecompiledCondLogical l:
                {
                    var op = l.LogicalOperator.ToUpperInvariant();
                    var text = $"{RenderCond(l.Left, op, labelResolver, primaryEntityName)} {op} {RenderCond(l.Right, op, labelResolver, primaryEntityName)}";
                    if (parentLogic != null && !string.Equals(parentLogic, op, StringComparison.Ordinal))
                        return $"({text})";
                    return text;
                }
                default:
                    return "?";
            }
        }

        private static string RenderCondOperand(
            DecompiledExpr? operand,
            DecompiledExpr? counterpart,
            DslOptionLabelResolver? labelResolver,
            string? primaryEntityName)
        {
            if (operand is DecompiledLiteralExpr lit &&
                counterpart is DecompiledFieldExpr field &&
                labelResolver != null)
            {
                var formatted = string.IsNullOrWhiteSpace(field.LookupName)
                    ? labelResolver.TryFormatAttributeValue(field.EntityName ?? primaryEntityName, field.AttributeName, lit.Value)
                    : labelResolver.TryFormatRelatedAttributeValue(primaryEntityName, field.LookupName, field.EntityName, field.AttributeName, lit.Value);
                if (!string.IsNullOrWhiteSpace(formatted))
                    return formatted;
            }
            return RenderExpr(operand, parentPrec: 0);
        }

        private static string RenderExpr(DecompiledExpr? expr, int parentPrec)
        {
            if (expr == null) return "?";
            switch (expr)
            {
                case DecompiledFieldExpr f:
                    return string.IsNullOrEmpty(f.LookupName) ? f.AttributeName : $"{f.LookupName}.{f.AttributeName}";

                case DecompiledLiteralExpr lit:
                    return lit.RawType switch
                    {
                        "String" => "\"" + lit.Value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
                        "Boolean" => lit.Value is "1" or "true" or "True" ? "true" : "false",
                        _ => lit.Value
                    };

                case DecompiledFnExpr fn:
                    return $"{fn.Name}({string.Join(", ", fn.Args.Select(a => RenderExpr(a, 0)))})";

                case DecompiledBinOpExpr bin:
                {
                    var (sym, prec, isRightAssocSensitive) = bin.Operator switch
                    {
                        "Add" => ("+", 1, false),
                        "Subtract" => ("-", 1, true),
                        "Multiply" => ("*", 2, false),
                        "Divide" => ("/", 2, true),
                        _ => (bin.Operator, 1, true)
                    };
                    var leftStr = RenderExpr(bin.Left, prec);
                    var rightStr = RenderExpr(bin.Right, isRightAssocSensitive ? prec + 1 : prec);
                    var combined = $"{leftStr} {sym} {rightStr}";
                    return prec < parentPrec ? $"({combined})" : combined;
                }

                default:
                    return "?";
            }
        }

        private static XElement? FindPropertyElement(XElement activityRef, string key)
        {
            var props = activityRef.Elements().FirstOrDefault(e => e.Name.LocalName == "ActivityReference.Properties");
            return props?.Elements().FirstOrDefault(e => e.Attribute(NsX + "Key")?.Value == key);
        }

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

        internal static List<string> SplitVbArrayItems(string raw)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return result;

            var match = NewObjectArrayRegex.Match(raw.Trim());
            if (!match.Success) return result;
            var body = match.Groups[1].Value;
            if (string.IsNullOrWhiteSpace(body)) return result;

            var cur = new StringBuilder();
            var inQuotes = false;
            for (var i = 0; i < body.Length; i++)
            {
                var ch = body[i];
                if (ch == '"')
                {
                    cur.Append(ch);
                    if (inQuotes && i + 1 < body.Length && body[i + 1] == '"')
                    {
                        cur.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else if (ch == ',' && !inQuotes)
                {
                    var token = cur.ToString().Trim();
                    if (token.Length > 0) result.Add(token);
                    cur.Clear();
                }
                else
                {
                    cur.Append(ch);
                }
            }
            var last = cur.ToString().Trim();
            if (last.Length > 0) result.Add(last);
            return result;
        }

        private static string UnquoteVbString(string token)
        {
            var s = token.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
                return s[1..^1].Replace("\"\"", "\"");
            return s;
        }
    }

    internal sealed class CalculatedDecompileResult
    {
        public string ParseStatus { get; set; } = "error"; // complete | partial | error
        public string? TargetAttribute { get; set; }
        public string FormulaText { get; set; } = "";
        public List<DecompiledBranch> Branches { get; } = new();
        public List<string> ParseIssues { get; } = new();
    }

    internal sealed class DecompiledBranch
    {
        public bool IsElse { get; init; }
        public DecompiledCondNode? Condition { get; init; }
        public DecompiledExpr? Value { get; init; }
    }

    internal abstract record DecompiledCondNode;
    internal sealed record DecompiledCondAtom(DecompiledExpr Left, string Operator, DecompiledExpr? Right) : DecompiledCondNode;
    internal sealed record DecompiledCondLogical(string LogicalOperator, DecompiledCondNode Left, DecompiledCondNode Right) : DecompiledCondNode;

    internal abstract record DecompiledExpr;
    internal sealed record DecompiledFieldExpr(string? LookupName, string? EntityName, string AttributeName) : DecompiledExpr;
    internal sealed record DecompiledLiteralExpr(string RawType, string Value) : DecompiledExpr;
    internal sealed record DecompiledFnExpr(string Name, IReadOnlyList<DecompiledExpr> Args) : DecompiledExpr;
    internal sealed record DecompiledBinOpExpr(string Operator, DecompiledExpr Left, DecompiledExpr Right) : DecompiledExpr;
}
