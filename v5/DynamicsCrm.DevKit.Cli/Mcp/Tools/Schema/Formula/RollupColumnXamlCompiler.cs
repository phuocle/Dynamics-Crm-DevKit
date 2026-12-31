#nullable enable
using System;
using System.Collections.Generic;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula
{
    /// <summary>
    /// Pure, deterministic compiler from <see cref="ValidatedRollupFormula"/> IR
    /// to exact Dataverse Rollup Column XAML (SourceType = 2).
    /// Verified against 12 real DEVKITV4 Rollup XAML samples:
    /// - Root x:Class="XrmWorkflow00000000000000000000000000000000"
    /// - Minimal namespaces: xmlns:mcwc included iff Related entity exists; xmlns:mxsq iff any filter exists
    /// - 3 Sequences inside RollupRuleStep1: Source, Target, Aggregate
    /// - Exact aggregate ExpressionOperators: Count, Sum, Average, Minimum, Maximum (all TargetType=&lt;x:Null /&gt;)
    /// </summary>
    internal static class RollupColumnXamlCompiler
    {
        private static readonly XNamespace NsDefault = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
        private static readonly XNamespace NsMcwc = "clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMva = "clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMxs = "clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMxsq = "clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMxswa = "clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsS = "clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsScg = "clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsSrs = "clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsThis = "clr-namespace:";
        private static readonly XNamespace NsX = "http://schemas.microsoft.com/winfx/2006/xaml";

        private const string WorkflowAssemblySuffix = ", Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private const string AqnEvaluateExpression = "Microsoft.Crm.Workflow.Activities.EvaluateExpression" + WorkflowAssemblySuffix;
        private const string AqnEvaluateCondition = "Microsoft.Crm.Workflow.Activities.EvaluateCondition" + WorkflowAssemblySuffix;
        private const string AqnEvaluateLogicalCondition = "Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition" + WorkflowAssemblySuffix;
        private const string EmptyClassName = "XrmWorkflow00000000000000000000000000000000";

        public static string Compile(ValidatedRollupFormula formula)
        {
            if (formula == null) throw new ArgumentNullException(nameof(formula));

            var hasRelated = formula.Related != null;
            var hasSourceFilter = formula.SourceFilter is { Conditions.Count: > 0 };
            var hasRelatedFilter = hasRelated && formula.RelatedFilter is { Conditions.Count: > 0 };
            var hasAnyFilter = hasSourceFilter || hasRelatedFilter;

            var varCounter = 0;
            string NextVar() => $"RollupRuleStep1_{++varCounter}";

            // 1. Source Sequence
            var hierDefault = string.IsNullOrWhiteSpace(formula.HierarchicalRelationshipName)
                ? "[Nothing]"
                : formula.HierarchicalRelationshipName;

            var sourceVars = new List<XElement>
            {
                new(NsDefault + "Variable",
                    new XAttribute(NsX + "TypeArguments", "x:String"),
                    new XAttribute("Default", hierDefault),
                    new XAttribute("Name", "HierarchicalRelationshipName"))
            };
            var sourceActs = new List<XElement>();
            if (hasSourceFilter)
                AppendFilterBlock(formula.SourceEntityLogicalName, formula.SourceFilter!, NextVar, sourceVars, sourceActs);

            var sourceSeq = new XElement(NsDefault + "Sequence",
                new XAttribute("DisplayName", "Source"),
                new XElement(NsDefault + "Sequence.Variables", sourceVars),
                sourceActs);

            // 2. Target Sequence
            XElement targetSeq;
            if (!hasRelated)
            {
                targetSeq = new XElement(NsDefault + "Sequence", new XAttribute("DisplayName", "Target"));
            }
            else
            {
                var rel = formula.Related!;
                var setAttr = new XElement(NsMcwc + "SetAttributeValue",
                    new XAttribute("DisplayName", $"{rel.ChildEntity}.{rel.LookupAttribute}.{rel.RelationshipSchemaName}"),
                    new XAttribute("Entity", $"[CreatedEntities(\"relatedlinked_{rel.RelationshipSchemaName}#{rel.LookupAttribute}#{rel.ChildEntity}#Temp\")]"),
                    new XAttribute("EntityName", rel.ChildEntity));

                if (!hasRelatedFilter)
                {
                    targetSeq = new XElement(NsDefault + "Sequence",
                        new XAttribute("DisplayName", "Target"),
                        setAttr);
                }
                else
                {
                    var targetVars = new List<XElement>();
                    var targetActs = new List<XElement>();
                    AppendFilterBlock(rel.ChildEntity, formula.RelatedFilter!, NextVar, targetVars, targetActs);

                    targetSeq = new XElement(NsDefault + "Sequence",
                        new XAttribute("DisplayName", "Target"),
                        new XElement(NsDefault + "Sequence.Variables", targetVars),
                        setAttr,
                        targetActs);
                }
            }

            // 3. Aggregate Sequence
            var aggOutVar = NextVar();
            var aggFieldVar = NextVar();
            var aggSeq = new XElement(NsDefault + "Sequence",
                new XAttribute("DisplayName", "Aggregate"),
                new XElement(NsDefault + "Sequence.Variables",
                    CreateVariable("x:Object", aggOutVar),
                    CreateVariable("x:Object", aggFieldVar)),
                CreateGetEntityProperty(formula.AggregateEntityLogicalName, formula.AggregateAttributeLogicalName, aggFieldVar),
                new XElement(NsMxswa + "ActivityReference",
                    new XAttribute("AssemblyQualifiedName", AqnEvaluateExpression),
                    new XAttribute("DisplayName", "EvaluateExpression"),
                    new XElement(NsMxswa + "ActivityReference.Arguments",
                        new XElement(NsDefault + "InArgument",
                            new XAttribute(NsX + "TypeArguments", "x:String"),
                            new XAttribute(NsX + "Key", "ExpressionOperator"),
                            formula.AggregateOperator),
                        new XElement(NsDefault + "InArgument",
                            new XAttribute(NsX + "TypeArguments", "s:Object[]"),
                            new XAttribute(NsX + "Key", "Parameters"),
                            $"[New Object() {{ {aggFieldVar} }}]"),
                        new XElement(NsDefault + "InArgument",
                            new XAttribute(NsX + "TypeArguments", "s:Type"),
                            new XAttribute(NsX + "Key", "TargetType"),
                            new XElement(NsMxswa + "ReferenceLiteral",
                                new XAttribute(NsX + "TypeArguments", "s:Type"),
                                new XElement(NsX + "Null"))),
                        new XElement(NsDefault + "OutArgument",
                            new XAttribute(NsX + "TypeArguments", "x:Object"),
                            new XAttribute(NsX + "Key", "Result"),
                            $"[{aggOutVar}]"))));

            var rootAttrs = new List<XAttribute>
            {
                new(NsX + "Class", EmptyClassName),
                new("xmlns", NsDefault.NamespaceName),
            };
            if (hasRelated)
                rootAttrs.Add(new(XNamespace.Xmlns + "mcwc", NsMcwc.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "mva", NsMva.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "mxs", NsMxs.NamespaceName));
            if (hasAnyFilter)
                rootAttrs.Add(new(XNamespace.Xmlns + "mxsq", NsMxsq.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "mxswa", NsMxswa.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "s", NsS.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "scg", NsScg.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "srs", NsSrs.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "this", NsThis.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "x", NsX.NamespaceName));

            var root = new XElement(NsDefault + "Activity",
                rootAttrs,
                new XElement(NsX + "Members",
                    new XElement(NsX + "Property",
                        new XAttribute("Name", "InputEntities"),
                        new XAttribute("Type", "InArgument(scg:IDictionary(x:String, mxs:Entity))")),
                    new XElement(NsX + "Property",
                        new XAttribute("Name", "CreatedEntities"),
                        new XAttribute("Type", "InArgument(scg:IDictionary(x:String, mxs:Entity))"))),
                new XElement(NsThis + $"{EmptyClassName}.InputEntities",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "scg:IDictionary(x:String, mxs:Entity)"))),
                new XElement(NsThis + $"{EmptyClassName}.CreatedEntities",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "scg:IDictionary(x:String, mxs:Entity)"))),
                new XElement(NsMva + "VisualBasic.Settings",
                    "Assembly references and imported namespaces for internal implementation"),
                new XElement(NsMxswa + "Workflow",
                    new XElement(NsDefault + "Sequence",
                        new XAttribute("DisplayName", "RollupRuleStep1"),
                        sourceSeq,
                        targetSeq,
                        aggSeq)));

            return root.ToString(SaveOptions.DisableFormatting);
        }

        private static void AppendFilterBlock(
            string entityName,
            ValidatedRollupFilter filter,
            Func<string> nextVar,
            List<XElement> vars,
            List<XElement> acts)
        {
            var conds = filter.Conditions;
            // Allocate logical result variables first (top-down, matching Dataverse Rollup Editor)
            var logicalOutVars = new List<string>(Math.Max(0, conds.Count - 1));
            for (var i = 0; i < conds.Count - 1; i++)
            {
                var v = nextVar();
                vars.Add(CreateVariable("x:Boolean", v, "False"));
                logicalOutVars.Add(v);
            }

            var condBoolVars = new List<string>(conds.Count);
            for (var i = 0; i < conds.Count; i++)
            {
                var c = conds[i];
                var condOut = nextVar();
                vars.Add(CreateVariable("x:Boolean", condOut, "False"));
                var lhsVar = nextVar();
                vars.Add(CreateVariable("x:Object", lhsVar));
                acts.Add(CreateGetEntityProperty(entityName, c.AttributeName, lhsVar));

                if (c.Operator is "Null" or "NotNull")
                {
                    acts.Add(CreateEvaluateCondition(c.Operator, paramVarOrNull: null, lhsVar, condOut));
                }
                else if (c.RightAttributeName != null)
                {
                    var rhsVar = nextVar();
                    vars.Add(CreateVariable("x:Object", rhsVar));
                    acts.Add(CreateGetEntityProperty(entityName, c.RightAttributeName, rhsVar));
                    acts.Add(CreateEvaluateCondition(c.Operator, rhsVar, lhsVar, condOut));
                }
                else if (c.RightLiteral != null)
                {
                    var rhsVar = nextVar();
                    vars.Add(CreateVariable("x:Object", rhsVar));
                    acts.Add(CreateCreateCrmType(c.RightLiteral, rhsVar));
                    acts.Add(CreateEvaluateCondition(c.Operator, rhsVar, lhsVar, condOut));
                }
                else
                {
                    throw new InvalidOperationException($"Rollup condition '{c.Operator}' missing right-hand operand.");
                }

                condBoolVars.Add(condOut);

                if (i > 0)
                {
                    var leftOperand = i == 1 ? condBoolVars[0] : logicalOutVars[conds.Count - 1 - (i - 1)];
                    var outLogical = logicalOutVars[conds.Count - 1 - i];
                    acts.Add(CreateEvaluateLogicalCondition(filter.LogicalOperator, leftOperand, condOut, outLogical));
                }
            }
        }

        private static XElement CreateVariable(string clrType, string name, string? defaultValue = null)
        {
            var el = new XElement(NsDefault + "Variable",
                new XAttribute(NsX + "TypeArguments", clrType));
            if (defaultValue != null)
                el.Add(new XAttribute("Default", defaultValue));
            el.Add(new XAttribute("Name", name));
            return el;
        }

        private static XElement CreateGetEntityProperty(string entityName, string attribute, string resultVar) =>
            new(NsMxswa + "GetEntityProperty",
                new XAttribute("Attribute", attribute),
                new XAttribute("Entity", "[InputEntities(\"primaryEntity\")]"),
                new XAttribute("EntityName", entityName),
                new XAttribute("Value", $"[{resultVar}]"),
                new XElement(NsMxswa + "GetEntityProperty.TargetType",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "s:Type"),
                        new XElement(NsMxswa + "ReferenceLiteral",
                            new XAttribute(NsX + "TypeArguments", "s:Type"),
                            new XElement(NsX + "Null")))));

        private static XElement CreateCreateCrmType(ValidatedRollupLiteral lit, string resultVar)
        {
            var clr = CalculatedColumnXamlCompiler.GetClrType(lit.Kind);
            var vbVal = "\"" + lit.FormattedValue.Replace("\"", "\"\"") + "\"";
            var parametersExpr = lit.Kind switch
            {
                CalcValueKind.String => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, {vbVal}, \"String\" }}]",
                CalcValueKind.Integer => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Integer, {vbVal} }}]",
                CalcValueKind.Decimal => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Decimal, {vbVal} }}]",
                CalcValueKind.Money => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Money, {vbVal} }}]",
                CalcValueKind.Boolean => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, {vbVal} }}]",
                CalcValueKind.DateTime => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.DateTime, {vbVal}, \"DateTime\" }}]",
                CalcValueKind.Picklist => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.OptionSetValue, {vbVal}, \"{lit.OptionSetSubtype ?? "Picklist"}\" }}]",
                _ => throw new ArgumentOutOfRangeException(nameof(lit.Kind))
            };

            return new XElement(NsMxswa + "ActivityReference",
                new XAttribute("AssemblyQualifiedName", AqnEvaluateExpression),
                new XAttribute("DisplayName", "EvaluateExpression"),
                new XElement(NsMxswa + "ActivityReference.Arguments",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "x:String"),
                        new XAttribute(NsX + "Key", "ExpressionOperator"),
                        "CreateCrmType"),
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "s:Object[]"),
                        new XAttribute(NsX + "Key", "Parameters"),
                        parametersExpr),
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "s:Type"),
                        new XAttribute(NsX + "Key", "TargetType"),
                        new XElement(NsMxswa + "ReferenceLiteral",
                            new XAttribute(NsX + "TypeArguments", "s:Type"),
                            new XAttribute("Value", clr))),
                    new XElement(NsDefault + "OutArgument",
                        new XAttribute(NsX + "TypeArguments", "x:Object"),
                        new XAttribute(NsX + "Key", "Result"),
                        $"[{resultVar}]")));
        }

        private static XElement CreateEvaluateCondition(string condOp, string? paramVarOrNull, string operandVar, string resultVar)
        {
            XElement paramEl = paramVarOrNull == null
                ? new XElement(NsX + "Null", new XAttribute(NsX + "Key", "Parameters"))
                : new XElement(NsDefault + "InArgument",
                    new XAttribute(NsX + "TypeArguments", "s:Object[]"),
                    new XAttribute(NsX + "Key", "Parameters"),
                    $"[New Object() {{ {paramVarOrNull} }}]");

            return new XElement(NsMxswa + "ActivityReference",
                new XAttribute("AssemblyQualifiedName", AqnEvaluateCondition),
                new XAttribute("DisplayName", "EvaluateCondition"),
                new XElement(NsMxswa + "ActivityReference.Arguments",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "mxsq:ConditionOperator"),
                        new XAttribute(NsX + "Key", "ConditionOperator"),
                        condOp),
                    paramEl,
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "x:Object"),
                        new XAttribute(NsX + "Key", "Operand"),
                        $"[{operandVar}]"),
                    new XElement(NsDefault + "OutArgument",
                        new XAttribute(NsX + "TypeArguments", "x:Boolean"),
                        new XAttribute(NsX + "Key", "Result"),
                        $"[{resultVar}]")));
        }

        private static XElement CreateEvaluateLogicalCondition(string logicalOp, string leftVar, string rightVar, string resultVar) =>
            new(NsMxswa + "ActivityReference",
                new XAttribute("AssemblyQualifiedName", AqnEvaluateLogicalCondition),
                new XAttribute("DisplayName", "EvaluateLogicalCondition"),
                new XElement(NsMxswa + "ActivityReference.Arguments",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "mxsq:LogicalOperator"),
                        new XAttribute(NsX + "Key", "LogicalOperator"),
                        logicalOp),
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "x:Boolean"),
                        new XAttribute(NsX + "Key", "LeftOperand"),
                        $"[{leftVar}]"),
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "x:Boolean"),
                        new XAttribute(NsX + "Key", "RightOperand"),
                        $"[{rightVar}]"),
                    new XElement(NsDefault + "OutArgument",
                        new XAttribute(NsX + "TypeArguments", "x:Boolean"),
                        new XAttribute(NsX + "Key", "Result"),
                        $"[{resultVar}]")));
    }
}
