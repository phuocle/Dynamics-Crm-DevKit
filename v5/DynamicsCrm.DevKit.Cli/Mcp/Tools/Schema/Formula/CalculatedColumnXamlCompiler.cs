#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula
{
    /// <summary>
    /// Pure, deterministic compiler from <see cref="ValidatedCalculatedFormula"/> IR
    /// to exact Dataverse Calculated Column XAML (SourceType = 1).
    /// Matches verified Dataverse Formula Editor conventions:
    /// - Root x:Class="XrmWorkflow00000000000000000000000000000000"
    /// - Zero extra namespaces beyond standard workflow namespaces (mxsq included iff conditions exist)
    /// - Every node inside SetAttributeValueStep uses TargetType = OutputColumnClrType
    /// - Every operand/argument of any function or arithmetic operator is wrapped in SelectFirstNonNull
    /// - Negative numeric literals compile as Subtract(SelectFirstNonNull(Integer "0"), SelectFirstNonNull(abs))
    /// </summary>
    internal static class CalculatedColumnXamlCompiler
    {
        private static readonly XNamespace NsDefault = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
        private static readonly XNamespace NsMcwc = "clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMva = "clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMxs = "clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMxsq = "clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsMxswa = "clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private static readonly XNamespace NsS = "clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsScg = "clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsSco = "clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsSrs = "clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private static readonly XNamespace NsThis = "clr-namespace:";
        private static readonly XNamespace NsX = "http://schemas.microsoft.com/winfx/2006/xaml";

        private const string WorkflowAssemblySuffix = ", Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private const string AqnConditionSequence = "Microsoft.Crm.Workflow.Activities.ConditionSequence" + WorkflowAssemblySuffix;
        private const string AqnConditionBranch = "Microsoft.Crm.Workflow.Activities.ConditionBranch" + WorkflowAssemblySuffix;
        private const string AqnComposite = "Microsoft.Crm.Workflow.Activities.Composite" + WorkflowAssemblySuffix;
        private const string AqnEvaluateExpression = "Microsoft.Crm.Workflow.Activities.EvaluateExpression" + WorkflowAssemblySuffix;
        private const string AqnEvaluateCondition = "Microsoft.Crm.Workflow.Activities.EvaluateCondition" + WorkflowAssemblySuffix;
        private const string AqnEvaluateLogicalCondition = "Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition" + WorkflowAssemblySuffix;

        private const string EmptyClassName = "XrmWorkflow00000000000000000000000000000000";

        public static string Compile(ValidatedCalculatedFormula formula)
        {
            if (formula == null) throw new ArgumentNullException(nameof(formula));
            if (formula.Branches.Count == 0)
                throw new InvalidOperationException("ValidatedCalculatedFormula must have at least one branch.");

            var outClr = GetClrType(formula.OutputKind);
            var hasConditions = formula.Branches.Any(b => !b.IsElse && b.Conditions.Count > 0);

            var seqVariables = new List<XElement>();
            var seqActivities = new List<XElement>();
            var trueVarAdded = false;
            var stepCounter = 2;

            foreach (var branch in formula.Branches)
            {
                var branchName = $"ConditionBranchStep{stepCounter++}";
                var actionStepName = $"SetAttributeValueStep{stepCounter++}";

                var isElse = branch.IsElse || branch.Conditions.Count == 0;
                string condExpr;

                if (isElse)
                {
                    if (!trueVarAdded)
                    {
                        seqVariables.Add(CreateVariable("x:Boolean", "True", "False"));
                        trueVarAdded = true;
                    }
                    var trueTmp = $"{branchName}_1";
                    seqVariables.Add(CreateVariable("x:Object", trueTmp));
                    seqActivities.Add(CreateEvaluateExpression(
                        "CreateCrmType",
                        "[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, \"true\" }]",
                        "x:Boolean",
                        trueTmp));
                    condExpr = "[True]";
                }
                else
                {
                    var condVar = $"{branchName}_condition";
                    seqVariables.Add(CreateVariable("x:Boolean", condVar, "False"));
                    var cIdx = 0;
                    string AllocObj()
                    {
                        var n = $"{branchName}_{++cIdx}";
                        seqVariables.Add(CreateVariable("x:Object", n));
                        return n;
                    }
                    string AllocBool()
                    {
                        var n = $"{branchName}_{++cIdx}";
                        seqVariables.Add(CreateVariable("x:Boolean", n, "False"));
                        return n;
                    }

                    var itemBoolVars = new List<string>(branch.Conditions.Count);
                    foreach (var cond in branch.Conditions)
                    {
                        var outBool = branch.Conditions.Count == 1 ? condVar : AllocBool();
                        var lhsVar = AllocObj();
                        seqActivities.Add(CreateGetEntityProperty(cond.LeftField, lhsVar, targetTypeClrOrNull: null));

                        if (cond.Operator is "Null" or "NotNull")
                        {
                            seqActivities.Add(CreateEvaluateCondition(cond.Operator, paramVars: null, lhsVar, outBool));
                        }
                        else if (cond.RightField != null)
                        {
                            var rhsVar = AllocObj();
                            seqActivities.Add(CreateGetEntityProperty(cond.RightField, rhsVar, targetTypeClrOrNull: null));
                            seqActivities.Add(CreateEvaluateCondition(cond.Operator, new[] { rhsVar }, lhsVar, outBool));
                        }
                        else if (cond.RightLiteral != null)
                        {
                            var rhsVar = AllocObj();
                            var rhsClr = GetClrType(cond.RightLiteral.Kind);
                            seqActivities.Add(CreateEvaluateExpression(
                                "CreateCrmType",
                                BuildCreateCrmTypeParameters(cond.RightLiteral),
                                rhsClr,
                                rhsVar));
                            seqActivities.Add(CreateEvaluateCondition(cond.Operator, new[] { rhsVar }, lhsVar, outBool));
                        }
                        else
                        {
                            throw new InvalidOperationException($"Condition operator '{cond.Operator}' missing right-hand operand.");
                        }

                        itemBoolVars.Add(outBool);
                    }

                    if (itemBoolVars.Count > 1)
                    {
                        var acc = itemBoolVars[0];
                        for (var i = 1; i < itemBoolVars.Count; i++)
                        {
                            var isLast = i == itemBoolVars.Count - 1;
                            var res = isLast ? condVar : AllocBool();
                            seqActivities.Add(CreateEvaluateLogicalCondition(branch.LogicalOperator, acc, itemBoolVars[i], res));
                            acc = res;
                        }
                    }

                    condExpr = $"[{condVar}]";
                }

                var actionSeq = CompileActionSequence(formula.EntityLogicalName, formula.AttributeLogicalName, outClr, actionStepName, branch.Value);
                seqActivities.Add(CreateConditionBranch(branchName, condExpr, actionSeq));
            }

            var rootAttrs = new List<XAttribute>
            {
                new(NsX + "Class", EmptyClassName),
                new("xmlns", NsDefault.NamespaceName),
                new(XNamespace.Xmlns + "mcwc", NsMcwc.NamespaceName),
                new(XNamespace.Xmlns + "mva", NsMva.NamespaceName),
                new(XNamespace.Xmlns + "mxs", NsMxs.NamespaceName),
            };
            if (hasConditions)
                rootAttrs.Add(new(XNamespace.Xmlns + "mxsq", NsMxsq.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "mxswa", NsMxswa.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "s", NsS.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "scg", NsScg.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "sco", NsSco.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "srs", NsSrs.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "this", NsThis.NamespaceName));
            rootAttrs.Add(new(XNamespace.Xmlns + "x", NsX.NamespaceName));

            var conditionSequence = new XElement(NsMxswa + "ActivityReference",
                new XAttribute("AssemblyQualifiedName", AqnConditionSequence),
                new XAttribute("DisplayName", "ConditionStep1"),
                new XElement(NsMxswa + "ActivityReference.Arguments",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "x:Boolean"),
                        new XAttribute(NsX + "Key", "Wait"),
                        "False")),
                new XElement(NsMxswa + "ActivityReference.Properties",
                    new XElement(NsSco + "Collection",
                        new XAttribute(NsX + "TypeArguments", "Variable"),
                        new XAttribute(NsX + "Key", "Variables"),
                        seqVariables),
                    new XElement(NsSco + "Collection",
                        new XAttribute(NsX + "TypeArguments", "Activity"),
                        new XAttribute(NsX + "Key", "Activities"),
                        seqActivities),
                    new XElement(NsX + "Boolean",
                        new XAttribute(NsX + "Key", "ContainsElseBranch"),
                        "False")));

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
                new XElement(NsMxswa + "Workflow", conditionSequence));

            return root.ToString(SaveOptions.DisableFormatting);
        }

        private static XElement CompileActionSequence(
            string entityName,
            string targetAttribute,
            string outClr,
            string stepName,
            ValidatedCalcExpr rootExpr)
        {
            var vars = new List<XElement>();
            var acts = new List<XElement>();
            var vIdx = 0;
            string AllocVar()
            {
                var n = $"{stepName}_{++vIdx}";
                vars.Add(CreateVariable("x:Object", n));
                return n;
            }

            string EmitExpr(ValidatedCalcExpr expr, bool wrapNonNull)
            {
                string rawVar;
                switch (expr)
                {
                    case ValidatedFieldExpr f:
                        rawVar = AllocVar();
                        acts.Add(CreateGetEntityProperty(f.Field, rawVar, targetTypeClrOrNull: outClr));
                        break;

                    case ValidatedLiteralExpr lit:
                        if (lit.Literal.IsNegative && lit.Literal.AbsoluteFormattedValue != null)
                        {
                            // Dataverse Formula Editor encodes negative numbers as Subtract(0, abs)
                            var zeroKind = CalcValueKind.Integer;
                            var absKind = lit.Literal.Kind == CalcValueKind.Integer ? CalcValueKind.Integer : CalcValueKind.Decimal;
                            var zeroExpr = new ValidatedLiteralExpr(new ValidatedCalcLiteral(zeroKind, "0"));
                            var absExpr = new ValidatedLiteralExpr(new ValidatedCalcLiteral(absKind, lit.Literal.AbsoluteFormattedValue));
                            return EmitExpr(new ValidatedBinaryOpExpr("Subtract", zeroExpr, absExpr), wrapNonNull);
                        }
                        rawVar = AllocVar();
                        acts.Add(CreateEvaluateExpression("CreateCrmType", BuildCreateCrmTypeParameters(lit.Literal), outClr, rawVar));
                        break;

                    case ValidatedNowExpr:
                        rawVar = AllocVar();
                        acts.Add(CreateEvaluateExpression("Now", "[New Object() {  }]", outClr, rawVar, preserveSpace: true));
                        break;

                    case ValidatedFunctionExpr fn:
                    {
                        var argVars = fn.Args.Select(a => EmitExpr(a, wrapNonNull: true)).ToList();
                        rawVar = AllocVar();
                        acts.Add(CreateEvaluateExpression(fn.OperatorName, $"[New Object() {{ {string.Join(", ", argVars)} }}]", outClr, rawVar));
                        break;
                    }

                    case ValidatedBinaryOpExpr bin:
                    {
                        var leftVar = EmitExpr(bin.Left, wrapNonNull: true);
                        var rightVar = EmitExpr(bin.Right, wrapNonNull: true);
                        rawVar = AllocVar();
                        acts.Add(CreateEvaluateExpression(bin.OperatorName, $"[New Object() {{ {leftVar}, {rightVar} }}]", outClr, rawVar));
                        break;
                    }

                    default:
                        throw new InvalidOperationException($"Unsupported expression node: {expr.GetType().Name}");
                }

                if (wrapNonNull)
                {
                    var nnVar = AllocVar();
                    acts.Add(CreateEvaluateExpression("SelectFirstNonNull", $"[New Object() {{ {rawVar} }}]", outClr, nnVar));
                    return nnVar;
                }

                return rawVar;
            }

            var resultVar = EmitExpr(rootExpr, wrapNonNull: false);

            var seq = new XElement(NsDefault + "Sequence",
                new XAttribute("DisplayName", stepName),
                new XElement(NsDefault + "Sequence.Variables", vars),
                new XElement(NsDefault + "Assign",
                    new XAttribute(NsX + "TypeArguments", "mxs:Entity"),
                    new XAttribute("To", "[CreatedEntities(\"primaryEntity#Temp\")]"),
                    new XAttribute("Value", $"[New Entity(\"{entityName}\")]")),
                new XElement(NsDefault + "Assign",
                    new XAttribute(NsX + "TypeArguments", "s:Guid"),
                    new XAttribute("To", "[CreatedEntities(\"primaryEntity#Temp\").Id]"),
                    new XAttribute("Value", "[InputEntities(\"primaryEntity\").Id]")));

            foreach (var a in acts) seq.Add(a);

            seq.Add(new XElement(NsMxswa + "SetEntityProperty",
                new XAttribute("Attribute", targetAttribute),
                new XAttribute("Entity", "[CreatedEntities(\"primaryEntity#Temp\")]"),
                new XAttribute("EntityName", entityName),
                new XAttribute("Value", $"[{resultVar}]"),
                new XElement(NsMxswa + "SetEntityProperty.TargetType",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "s:Type"),
                        new XElement(NsMxswa + "ReferenceLiteral",
                            new XAttribute(NsX + "TypeArguments", "s:Type"),
                            new XAttribute("Value", outClr))))));

            seq.Add(new XElement(NsMcwc + "SetAttributeValue",
                new XAttribute("DisplayName", stepName),
                new XAttribute("Entity", "[CreatedEntities(\"primaryEntity#Temp\")]"),
                new XAttribute("EntityName", entityName)));

            seq.Add(new XElement(NsDefault + "Assign",
                new XAttribute(NsX + "TypeArguments", "mxs:Entity"),
                new XAttribute("To", "[InputEntities(\"primaryEntity\")]"),
                new XAttribute("Value", "[CreatedEntities(\"primaryEntity#Temp\")]")));

            return seq;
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

        private static XElement CreateGetEntityProperty(ValidatedFieldAccess field, string resultVar, string? targetTypeClrOrNull)
        {
            var refLit = targetTypeClrOrNull != null
                ? new XElement(NsMxswa + "ReferenceLiteral",
                    new XAttribute(NsX + "TypeArguments", "s:Type"),
                    new XAttribute("Value", targetTypeClrOrNull))
                : new XElement(NsMxswa + "ReferenceLiteral",
                    new XAttribute(NsX + "TypeArguments", "s:Type"),
                    new XElement(NsX + "Null"));

            return new XElement(NsMxswa + "GetEntityProperty",
                new XAttribute("Attribute", field.AttributeName),
                new XAttribute("Entity", field.EntityExpression),
                new XAttribute("EntityName", field.EntityName),
                new XAttribute("Value", $"[{resultVar}]"),
                new XElement(NsMxswa + "GetEntityProperty.TargetType",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "s:Type"),
                        refLit)));
        }

        private static XElement CreateEvaluateExpression(string exprOp, string parametersExpr, string targetTypeClr, string resultVar, bool preserveSpace = false)
        {
            var paramEl = new XElement(NsDefault + "InArgument",
                new XAttribute(NsX + "TypeArguments", "s:Object[]"),
                new XAttribute(NsX + "Key", "Parameters"));
            if (preserveSpace)
                paramEl.Add(new XAttribute(XNamespace.Xml + "space", "preserve"));
            paramEl.Value = parametersExpr;

            return new XElement(NsMxswa + "ActivityReference",
                new XAttribute("AssemblyQualifiedName", AqnEvaluateExpression),
                new XAttribute("DisplayName", "EvaluateExpression"),
                new XElement(NsMxswa + "ActivityReference.Arguments",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "x:String"),
                        new XAttribute(NsX + "Key", "ExpressionOperator"),
                        exprOp),
                    paramEl,
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "s:Type"),
                        new XAttribute(NsX + "Key", "TargetType"),
                        new XElement(NsMxswa + "ReferenceLiteral",
                            new XAttribute(NsX + "TypeArguments", "s:Type"),
                            new XAttribute("Value", targetTypeClr))),
                    new XElement(NsDefault + "OutArgument",
                        new XAttribute(NsX + "TypeArguments", "x:Object"),
                        new XAttribute(NsX + "Key", "Result"),
                        $"[{resultVar}]")));
        }

        private static XElement CreateEvaluateCondition(string condOp, IReadOnlyList<string>? paramVars, string operandVar, string resultVar)
        {
            XElement paramEl = paramVars == null
                ? new XElement(NsX + "Null", new XAttribute(NsX + "Key", "Parameters"))
                : new XElement(NsDefault + "InArgument",
                    new XAttribute(NsX + "TypeArguments", "s:Object[]"),
                    new XAttribute(NsX + "Key", "Parameters"),
                    $"[New Object() {{ {string.Join(", ", paramVars)} }}]");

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

        private static XElement CreateEvaluateLogicalCondition(string logicalOp, string leftVar, string rightVar, string resultVar)
        {
            return new XElement(NsMxswa + "ActivityReference",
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

        private static XElement CreateConditionBranch(string branchName, string condExpr, XElement actionSeq)
        {
            return new XElement(NsMxswa + "ActivityReference",
                new XAttribute("AssemblyQualifiedName", AqnConditionBranch),
                new XAttribute("DisplayName", branchName),
                new XElement(NsMxswa + "ActivityReference.Arguments",
                    new XElement(NsDefault + "InArgument",
                        new XAttribute(NsX + "TypeArguments", "x:Boolean"),
                        new XAttribute(NsX + "Key", "Condition"),
                        condExpr)),
                new XElement(NsMxswa + "ActivityReference.Properties",
                    new XElement(NsMxswa + "ActivityReference",
                        new XAttribute(NsX + "Key", "Then"),
                        new XAttribute("AssemblyQualifiedName", AqnComposite),
                        new XAttribute("DisplayName", branchName),
                        new XElement(NsMxswa + "ActivityReference.Properties",
                            new XElement(NsSco + "Collection",
                                new XAttribute(NsX + "TypeArguments", "Variable"),
                                new XAttribute(NsX + "Key", "Variables")),
                            new XElement(NsSco + "Collection",
                                new XAttribute(NsX + "TypeArguments", "Activity"),
                                new XAttribute(NsX + "Key", "Activities"),
                                actionSeq))),
                    new XElement(NsX + "Null", new XAttribute(NsX + "Key", "Else")),
                    new XElement(NsX + "Null", new XAttribute(NsX + "Key", "Description"))));
        }

        internal static string GetClrType(CalcValueKind kind) => kind switch
        {
            CalcValueKind.String => "x:String",
            CalcValueKind.Integer => "x:Int32",
            CalcValueKind.Decimal => "x:Decimal",
            CalcValueKind.Money => "mxs:Money",
            CalcValueKind.Boolean => "x:Boolean",
            CalcValueKind.DateTime => "s:DateTime",
            CalcValueKind.Picklist => "mxs:OptionSetValue",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        private static string BuildCreateCrmTypeParameters(ValidatedCalcLiteral lit)
        {
            var vbVal = EscapeVbString(lit.FormattedValue);
            return lit.Kind switch
            {
                CalcValueKind.String => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, {vbVal}, \"String\" }}]",
                CalcValueKind.Integer => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Integer, {vbVal} }}]",
                CalcValueKind.Decimal => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Decimal, {vbVal} }}]",
                CalcValueKind.Money => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Money, {vbVal} }}]",
                CalcValueKind.Boolean => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, {vbVal} }}]",
                CalcValueKind.DateTime => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.DateTime, {vbVal}, \"DateTime\" }}]",
                CalcValueKind.Picklist => $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.OptionSetValue, {vbVal}, \"Picklist\" }}]",
                _ => throw new ArgumentOutOfRangeException(nameof(lit.Kind))
            };
        }

        private static string EscapeVbString(string s)
        {
            // Inside VB expression string literal: double-quote is escaped as ""
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
