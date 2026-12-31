#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// Compiles a validated <see cref="ResolvedBusinessRule"/> into Dataverse Business Rule XAML
    /// matching verified templates T0-T12b from DEVKITV4 real samples.
    /// </summary>
    internal static class BusinessRuleXamlCompiler
    {
        private const string CrmWorkflowAsm = "Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";

        private static readonly string ConditionSequenceAsm = $"Microsoft.Crm.Workflow.Activities.ConditionSequence, {CrmWorkflowAsm}";
        private static readonly string ConditionBranchAsm = $"Microsoft.Crm.Workflow.Activities.ConditionBranch, {CrmWorkflowAsm}";
        private static readonly string CompositeAsm = $"Microsoft.Crm.Workflow.Activities.Composite, {CrmWorkflowAsm}";
        private static readonly string ActionCompositeAsm = $"Microsoft.Crm.Workflow.Activities.ActionComposite, {CrmWorkflowAsm}";
        private static readonly string EvaluateExpressionAsm = $"Microsoft.Crm.Workflow.Activities.EvaluateExpression, {CrmWorkflowAsm}";
        private static readonly string EvaluateConditionAsm = $"Microsoft.Crm.Workflow.Activities.EvaluateCondition, {CrmWorkflowAsm}";
        private static readonly string EvaluateLogicalConditionAsm = $"Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, {CrmWorkflowAsm}";

        internal static string Compile(ResolvedBusinessRule rule, Guid workflowId, Func<Guid>? guidFactory = null)
        {
            if (rule == null) throw new ArgumentNullException(nameof(rule));
            var nextGuid = guidFactory ?? Guid.NewGuid;
            var className = $"XrmWorkflow{(workflowId == Guid.Empty ? nextGuid() : workflowId):N}";

            var needsMcwo = HasAnyAction(rule.Branches, a => a.Kind is BusinessRuleActionKind.ShowError or BusinessRuleActionKind.Recommendation);
            var needsMxsw = HasAnyTimeSpan(rule.Branches);

            var seqVariables = new List<string>();
            var seqActivities = new List<string>();

            var conditionStepCounter = 1; // ConditionStep1 is the sequence
            var actionStepCounter = 0;
            var hasTrueVariable = false;

            foreach (var branch in rule.Branches)
            {
                conditionStepCounter++;
                var branchName = $"ConditionBranchStep{conditionStepCounter}";

                if (branch.IsElse)
                {
                    if (!hasTrueVariable)
                    {
                        seqVariables.Add("<Variable x:TypeArguments=\"x:Boolean\" Default=\"False\" Name=\"True\" />");
                        hasTrueVariable = true;
                    }
                    var elseVar = $"{branchName}_1";
                    seqVariables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{elseVar}\" />");
                    seqActivities.Add(EmitEvaluateExpression(
                        "CreateCrmType",
                        "[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, \"true\" }]",
                        "x:Boolean",
                        elseVar));

                    var thenActivities = EmitActionList(rule.EntityName, branch.Actions, ref actionStepCounter, nextGuid);
                    seqActivities.Add(EmitConditionBranch(branchName, "[True]", thenActivities, branch.Description));
                }
                else
                {
                    var conditionVar = $"{branchName}_condition";
                    seqVariables.Add($"<Variable x:TypeArguments=\"x:Boolean\" Default=\"False\" Name=\"{conditionVar}\" />");

                    var varIndex = 0;
                    string NextVar() => $"{branchName}_{++varIndex}";

                    var ruleCount = branch.Conditions.Count;
                    var intermediateVars = new List<string>();
                    if (ruleCount > 2)
                    {
                        for (var k = 0; k < ruleCount - 2; k++)
                        {
                            var iv = NextVar();
                            intermediateVars.Add(iv);
                            seqVariables.Add($"<Variable x:TypeArguments=\"x:Boolean\" Default=\"False\" Name=\"{iv}\" />");
                        }
                    }

                    var ruleResultVars = new List<string>(ruleCount);
                    for (var i = 0; i < ruleCount; i++)
                    {
                        string resultVar;
                        if (ruleCount == 1)
                        {
                            resultVar = conditionVar;
                        }
                        else
                        {
                            resultVar = NextVar();
                            seqVariables.Add($"<Variable x:TypeArguments=\"x:Boolean\" Default=\"False\" Name=\"{resultVar}\" />");
                        }

                        EmitConditionEvaluation(
                            rule.EntityName,
                            branch.Conditions[i],
                            resultVar,
                            NextVar,
                            seqVariables,
                            seqActivities);
                        ruleResultVars.Add(resultVar);

                        if (i > 0)
                        {
                            var logicalOp = branch.IsOrLogic ? "Or" : "And";
                            var left = i == 1 ? ruleResultVars[0] : intermediateVars[ruleCount - 1 - i];
                            var right = ruleResultVars[i];
                            var target = i == ruleCount - 1 ? conditionVar : intermediateVars[ruleCount - 2 - i];
                            seqActivities.Add(EmitEvaluateLogicalCondition(logicalOp, left, right, target));
                        }
                    }

                    var thenActivities = EmitActionList(rule.EntityName, branch.Actions, ref actionStepCounter, nextGuid);
                    seqActivities.Add(EmitConditionBranch(branchName, $"[{conditionVar}]", thenActivities, branch.Description));
                }
            }

            var sb = new StringBuilder(4096);
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-16\"?>");
            sb.Append($"<Activity x:Class=\"{className}\" ");
            sb.Append("xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" ");
            sb.Append("xmlns:mcwc=\"clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35\" ");
            if (needsMcwo)
                sb.Append("xmlns:mcwo=\"clr-namespace:Microsoft.Crm.Workflow.ObjectModel;assembly=Microsoft.Crm, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35\" ");
            sb.Append("xmlns:mva=\"clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35\" ");
            sb.Append("xmlns:mxs=\"clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35\" ");
            sb.Append("xmlns:mxsq=\"clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35\" ");
            if (needsMxsw)
                sb.Append("xmlns:mxsw=\"clr-namespace:Microsoft.Xrm.Sdk.Workflow;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35\" ");
            sb.Append("xmlns:mxswa=\"clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35\" ");
            sb.Append("xmlns:s=\"clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089\" ");
            sb.Append("xmlns:scg=\"clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089\" ");
            sb.Append("xmlns:sco=\"clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089\" ");
            sb.Append("xmlns:srs=\"clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089\" ");
            sb.Append("xmlns:this=\"clr-namespace:\" ");
            sb.Append("xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">");

            sb.Append("<x:Members>");
            sb.Append("<x:Property Name=\"InputEntities\" Type=\"InArgument(scg:IDictionary(x:String, mxs:Entity))\" />");
            sb.Append("<x:Property Name=\"CreatedEntities\" Type=\"InArgument(scg:IDictionary(x:String, mxs:Entity))\" />");
            sb.Append("</x:Members>");
            sb.Append($"<this:{className}.InputEntities><InArgument x:TypeArguments=\"scg:IDictionary(x:String, mxs:Entity)\" /></this:{className}.InputEntities>");
            sb.Append($"<this:{className}.CreatedEntities><InArgument x:TypeArguments=\"scg:IDictionary(x:String, mxs:Entity)\" /></this:{className}.CreatedEntities>");
            sb.Append("<mva:VisualBasic.Settings>Assembly references and imported namespaces for internal implementation</mva:VisualBasic.Settings>");

            sb.Append("<mxswa:Workflow>");
            sb.Append($"<mxswa:ActivityReference AssemblyQualifiedName=\"{ConditionSequenceAsm}\" DisplayName=\"ConditionStep1\">");
            sb.Append("<mxswa:ActivityReference.Arguments><InArgument x:TypeArguments=\"x:Boolean\" x:Key=\"Wait\">False</InArgument></mxswa:ActivityReference.Arguments>");
            sb.Append("<mxswa:ActivityReference.Properties>");
            sb.Append("<sco:Collection x:TypeArguments=\"Variable\" x:Key=\"Variables\">");
            foreach (var v in seqVariables) sb.Append(v);
            sb.Append("</sco:Collection>");
            sb.Append("<sco:Collection x:TypeArguments=\"Activity\" x:Key=\"Activities\">");
            foreach (var a in seqActivities) sb.Append(a);
            sb.Append("</sco:Collection>");
            sb.Append("<x:Boolean x:Key=\"ContainsElseBranch\">False</x:Boolean>");
            sb.Append("</mxswa:ActivityReference.Properties>");
            sb.Append("</mxswa:ActivityReference>");
            sb.Append("</mxswa:Workflow>");
            sb.Append("</Activity>");

            return sb.ToString();
        }

        private static void EmitConditionEvaluation(
            string entityName,
            ResolvedCondition cond,
            string resultVar,
            Func<string> nextVar,
            List<string> variables,
            List<string> activities)
        {
            var fieldVar = nextVar();
            variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{fieldVar}\" />");
            activities.Add(EmitGetEntityProperty(entityName, cond.Field, fieldVar, targetType: null));

            if (cond.Operator is BusinessRuleConditionOperator.Null or BusinessRuleConditionOperator.NotNull)
            {
                var opName = cond.Operator == BusinessRuleConditionOperator.Null ? "Null" : "NotNull";
                activities.Add(EmitEvaluateCondition(opName, fieldVar, paramVar: null, resultVar));
                return;
            }

            string rhsVar;
            if (!string.IsNullOrWhiteSpace(cond.CompareField))
            {
                rhsVar = nextVar();
                variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{rhsVar}\" />");
                activities.Add(EmitGetEntityProperty(entityName, cond.CompareField!, rhsVar, targetType: null));
            }
            else if (cond.Formula != null)
            {
                rhsVar = EmitFormulaActivities(
                    entityName,
                    cond.Formula,
                    inCondition: true,
                    nextVar,
                    variables,
                    activities);
            }
            else if (cond.LiteralValue != null)
            {
                rhsVar = EmitTypedValueEvaluation(
                    cond.LiteralValue,
                    inCondition: true,
                    nextVar,
                    variables,
                    activities);
            }
            else
            {
                throw new InvalidOperationException($"Binary condition on '{cond.Field}' has no right-hand operand.");
            }

            var crmOp = cond.Operator switch
            {
                BusinessRuleConditionOperator.Equal => "Equal",
                BusinessRuleConditionOperator.NotEqual => "NotEqual",
                BusinessRuleConditionOperator.GreaterThan => "GreaterThan",
                BusinessRuleConditionOperator.GreaterEqual => "GreaterEqual",
                BusinessRuleConditionOperator.LessThan => "LessThan",
                BusinessRuleConditionOperator.LessEqual => "LessEqual",
                BusinessRuleConditionOperator.Contains => "Contains",
                BusinessRuleConditionOperator.DoesNotContain => "DoesNotContain",
                BusinessRuleConditionOperator.BeginsWith => "BeginsWith",
                BusinessRuleConditionOperator.DoesNotBeginWith => "DoesNotBeginWith",
                BusinessRuleConditionOperator.EndsWith => "EndsWith",
                BusinessRuleConditionOperator.DoesNotEndWith => "DoesNotEndWith",
                _ => throw new InvalidOperationException($"Unsupported condition operator '{cond.Operator}'.")
            };
            activities.Add(EmitEvaluateCondition(crmOp, fieldVar, rhsVar, resultVar));
        }

        private static string EmitActionList(
            string entityName,
            List<ResolvedAction> actions,
            ref int actionStepCounter,
            Func<Guid> nextGuid)
        {
            var sb = new StringBuilder();
            foreach (var action in actions)
                sb.Append(EmitAction(entityName, action, ref actionStepCounter, nextGuid));
            return sb.ToString();
        }

        private static string EmitAction(
            string entityName,
            ResolvedAction action,
            ref int actionStepCounter,
            Func<Guid> nextGuid)
        {
            actionStepCounter++;
            var stepNo = actionStepCounter;
            var labelSuffix = string.IsNullOrWhiteSpace(action.Label) ? "" : $": {XmlAttr(action.Label!)}";
            var fieldAttr = XmlAttr(action.Field);
            var entityAttr = XmlAttr(entityName);

            switch (action.Kind)
            {
                case BusinessRuleActionKind.Lock:
                case BusinessRuleActionKind.Unlock:
                {
                    var readOnly = action.Kind == BusinessRuleActionKind.Lock ? "True" : "False";
                    return $"<Sequence DisplayName=\"SetDisplayModeStep{stepNo}{labelSuffix}\">" +
                           $"<mcwc:SetDisplayMode ControlId=\"{fieldAttr}\" ControlType=\"standard\" Entity=\"[InputEntities(&quot;primaryEntity&quot;)]\" EntityName=\"{entityAttr}\" IsReadOnly=\"{readOnly}\" />" +
                           "</Sequence>";
                }

                case BusinessRuleActionKind.Show:
                case BusinessRuleActionKind.Hide:
                {
                    var isVisible = action.Kind == BusinessRuleActionKind.Show ? "True" : "False";
                    return $"<Sequence DisplayName=\"SetVisibilityStep{stepNo}{labelSuffix}\">" +
                           $"<mcwc:SetVisibility ControlId=\"{fieldAttr}\" ControlType=\"standard\" Entity=\"[InputEntities(&quot;primaryEntity&quot;)]\" EntityName=\"{entityAttr}\" IsVisible=\"{isVisible}\" />" +
                           "</Sequence>";
                }

                case BusinessRuleActionKind.SetRequired:
                case BusinessRuleActionKind.SetOptional:
                {
                    var level = action.Kind == BusinessRuleActionKind.SetRequired ? "Required" : "None";
                    return $"<Sequence DisplayName=\"SetFieldRequiredLevelStep{stepNo}{labelSuffix}\">" +
                           $"<Assign x:TypeArguments=\"mxs:Entity\" To=\"[CreatedEntities(&quot;primaryEntity#Temp&quot;)]\" Value=\"[New Entity(&quot;{entityAttr}&quot;)]\" />" +
                           "<Assign x:TypeArguments=\"s:Guid\" To=\"[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]\" Value=\"[InputEntities(&quot;primaryEntity&quot;).Id]\" />" +
                           $"<mcwc:SetFieldRequiredLevel ControlId=\"{fieldAttr}\" ControlType=\"standard\" DisplayName=\"SetFieldRequiredLevelStep{stepNo}\" Entity=\"[InputEntities(&quot;primaryEntity&quot;)]\" EntityName=\"{entityAttr}\" RequiredLevel=\"{level}\" />" +
                           "</Sequence>";
                }

                case BusinessRuleActionKind.SetValue:
                case BusinessRuleActionKind.Clear:
                case BusinessRuleActionKind.SetDefault:
                {
                    var isDefault = action.Kind == BusinessRuleActionKind.SetDefault;
                    var prefix = isDefault ? $"SetDefaultValueStep{stepNo}" : $"SetAttributeValueStep{stepNo}";
                    var elementTag = isDefault ? "mcwc:SetDefaultValue" : "mcwc:SetAttributeValue";
                    var targetType = GetClrTargetType(action.FieldType);

                    var vars = new List<string>();
                    var acts = new List<string>();
                    var vIdx = 0;
                    string NextVar() => $"{prefix}_{++vIdx}";

                    string resultVar;
                    if (action.Kind == BusinessRuleActionKind.Clear)
                    {
                        resultVar = NextVar();
                        vars.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{resultVar}\" />");
                    }
                    else if (!string.IsNullOrWhiteSpace(action.SourceField))
                    {
                        resultVar = NextVar();
                        vars.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{resultVar}\" />");
                        acts.Add(EmitGetEntityProperty(entityName, action.SourceField!, resultVar, targetType));
                    }
                    else if (action.Formula != null)
                    {
                        resultVar = EmitFormulaActivities(
                            entityName,
                            action.Formula,
                            inCondition: false,
                            NextVar,
                            vars,
                            acts);
                    }
                    else if (action.LiteralValue != null)
                    {
                        resultVar = EmitTypedValueEvaluation(
                            action.LiteralValue,
                            inCondition: false,
                            NextVar,
                            vars,
                            acts);
                    }
                    else
                    {
                        throw new InvalidOperationException($"Action '{action.Kind}' on '{action.Field}' has no value source.");
                    }

                    var sb = new StringBuilder();
                    sb.Append($"<Sequence DisplayName=\"{prefix}{labelSuffix}\">");
                    sb.Append("<Sequence.Variables>");
                    foreach (var v in vars) sb.Append(v);
                    sb.Append("</Sequence.Variables>");
                    sb.Append($"<Assign x:TypeArguments=\"mxs:Entity\" To=\"[CreatedEntities(&quot;primaryEntity#Temp&quot;)]\" Value=\"[New Entity(&quot;{entityAttr}&quot;)]\" />");
                    sb.Append("<Assign x:TypeArguments=\"s:Guid\" To=\"[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]\" Value=\"[InputEntities(&quot;primaryEntity&quot;).Id]\" />");
                    foreach (var a in acts) sb.Append(a);
                    sb.Append($"<mxswa:SetEntityProperty Attribute=\"{fieldAttr}\" Entity=\"[CreatedEntities(&quot;primaryEntity#Temp&quot;)]\" EntityName=\"{entityAttr}\" Value=\"[{resultVar}]\">");
                    sb.Append($"<mxswa:SetEntityProperty.TargetType><InArgument x:TypeArguments=\"s:Type\"><mxswa:ReferenceLiteral x:TypeArguments=\"s:Type\" Value=\"{targetType}\" /></InArgument></mxswa:SetEntityProperty.TargetType>");
                    sb.Append("</mxswa:SetEntityProperty>");
                    sb.Append($"<{elementTag} DisplayName=\"{prefix}\" Entity=\"[CreatedEntities(&quot;primaryEntity#Temp&quot;)]\" EntityName=\"{entityAttr}\" />");
                    sb.Append("<Assign x:TypeArguments=\"mxs:Entity\" To=\"[InputEntities(&quot;primaryEntity&quot;)]\" Value=\"[CreatedEntities(&quot;primaryEntity#Temp&quot;)]\" />");
                    sb.Append("</Sequence>");
                    return sb.ToString();
                }

                case BusinessRuleActionKind.ShowError:
                {
                    var labelId = nextGuid().ToString("D");
                    var msg = XmlAttr(action.Message ?? "");
                    return $"<Sequence DisplayName=\"SetMessageStep{stepNo}{labelSuffix}\">" +
                           $"<mcwc:SetMessage ControlId=\"{fieldAttr}\" Entity=\"[InputEntities(&quot;primaryEntity&quot;)]\" EntityName=\"{entityAttr}\" Level=\"[Nothing]\">" +
                           "<mcwc:SetMessage.StepLabels>" +
                           $"<mcwo:StepLabel Description=\"{msg}\" LabelId=\"{labelId}\" LanguageCode=\"{action.LanguageCode}\" />" +
                           "</mcwc:SetMessage.StepLabels>" +
                           "</mcwc:SetMessage>" +
                           "</Sequence>";
                }

                case BusinessRuleActionKind.Recommendation:
                {
                    actionStepCounter++;
                    var actionCompositeStep = actionStepCounter;
                    var childXaml = EmitActionList(entityName, action.ChildActions, ref actionStepCounter, nextGuid);
                    var detailsId = nextGuid().ToString("D");
                    var titleId = nextGuid().ToString("D");
                    var processId = nextGuid().ToString("D");
                    var uniqueId = nextGuid().ToString("N");
                    var titleText = XmlAttr(action.Title ?? "");
                    var detailsText = XmlAttr(action.Details ?? action.Message ?? action.Title ?? "");

                    return $"<Sequence DisplayName=\"SetMessageStep{stepNo}{labelSuffix}\">" +
                           $"<mcwc:SetMessage ControlId=\"{fieldAttr}\" Entity=\"[InputEntities(&quot;primaryEntity&quot;)]\" EntityName=\"{entityAttr}\" Level=\"RECOMMENDATION\">" +
                           "<mcwc:SetMessage.Activities>" +
                           $"<mxswa:ActivityReference AssemblyQualifiedName=\"{ActionCompositeAsm}\" DisplayName=\"ActionStep{actionCompositeStep}: Action step\">" +
                           "<mxswa:ActivityReference.Properties>" +
                           "<sco:Collection x:TypeArguments=\"Variable\" x:Key=\"Variables\" />" +
                           $"<sco:Collection x:TypeArguments=\"Activity\" x:Key=\"Activities\">{childXaml}</sco:Collection>" +
                           "<sco:Collection x:TypeArguments=\"mcwo:StepLabel\" x:Key=\"StepLabels\">" +
                           $"<mcwo:StepLabel Description=\"{detailsText}\" LabelId=\"{detailsId}\" LanguageCode=\"{action.LanguageCode}\" />" +
                           "</sco:Collection>" +
                           "<x:Null x:Key=\"ActionId\" />" +
                           "<x:Int32 x:Key=\"ActionType\">4</x:Int32>" +
                           $"<s:Guid x:Key=\"ProcessId\">{processId}</s:Guid>" +
                           $"<x:String x:Key=\"UniqueName\">id_{uniqueId}ActionStep</x:String>" +
                           "<x:Null x:Key=\"TriggerEvents\" />" +
                           "<x:Null x:Key=\"ActionControl\" />" +
                           "</mxswa:ActivityReference.Properties>" +
                           "</mxswa:ActivityReference>" +
                           "</mcwc:SetMessage.Activities>" +
                           "<mcwc:SetMessage.StepLabels>" +
                           $"<mcwo:StepLabel Description=\"{titleText}\" LabelId=\"{titleId}\" LanguageCode=\"{action.LanguageCode}\" />" +
                           "</mcwc:SetMessage.StepLabels>" +
                           "</mcwc:SetMessage>" +
                           "</Sequence>";
                }

                default:
                    throw new InvalidOperationException($"Unsupported action kind '{action.Kind}'.");
            }
        }

        private static string EmitTypedValueEvaluation(
            ResolvedTypedValue val,
            bool inCondition,
            Func<string> nextVar,
            List<string> variables,
            List<string> activities)
        {
            if (val.ValueType is BusinessRuleValueType.Lookup or BusinessRuleValueType.Customer or BusinessRuleValueType.Owner)
            {
                var resultVar = nextVar();
                var guidVar = nextVar();
                variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{resultVar}\" />");
                variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{guidVar}\" />");

                var guidLiteral = val.LookupId!.Value.ToString("D");
                var guidTargetType = inCondition ? "s:Guid" : "mxs:EntityReference";
                var refTargetType = inCondition ? null : "mxs:EntityReference";

                activities.Add(EmitEvaluateExpression(
                    "CreateCrmType",
                    $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Guid, \"{guidLiteral}\", \"UniqueIdentifier\" }}]",
                    guidTargetType,
                    guidVar));

                var entityEsc = VbString(val.LookupEntity!);
                var nameEsc = VbString(val.LookupEncodedName ?? "");
                activities.Add(EmitEvaluateExpression(
                    "CreateCrmType",
                    $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.EntityReference, \"{entityEsc}\", \"{nameEsc}\", {guidVar}, \"Lookup\" }}]",
                    refTargetType,
                    resultVar));

                return resultVar;
            }

            var outVar = nextVar();
            variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{outVar}\" />");
            var (wfPropType, targetType) = GetCreateCrmTypeSpec(val.ValueType);
            var formattedEsc = VbString(val.FormattedValue ?? "");
            var parameters = string.IsNullOrEmpty(val.SubType)
                ? $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.{wfPropType}, \"{formattedEsc}\" }}]"
                : $"[New Object() {{ Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.{wfPropType}, \"{formattedEsc}\", \"{VbString(val.SubType)}\" }}]";

            activities.Add(EmitEvaluateExpression("CreateCrmType", parameters, targetType, outVar));
            return outVar;
        }

        private static string EmitFormulaActivities(
            string entityName,
            ResolvedFormula formula,
            bool inCondition,
            Func<string> nextVar,
            List<string> variables,
            List<string> activities)
        {
            // Verified against DKBR-A07 (Action formula) & DKBR-B07 (Condition formula):
            // In Condition: GetEntityProperty, SelectFirstNonNull, and Add/Subtract/Multiply/Divide use TargetType=<x:Null /> (only CreateCrmType uses concrete type).
            // In Action: all steps use the concrete CLR targetType of the result column.
            var concreteType = GetClrTargetType(formula.ResultType);
            var exprTargetType = inCondition ? null : concreteType;

            var resultVar = nextVar();
            var leftSelectedVar = nextVar();
            var leftRawVar = nextVar();
            var rightSelectedVar = nextVar();

            variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{resultVar}\" />");
            variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{leftSelectedVar}\" />");
            variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{leftRawVar}\" />");
            variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{rightSelectedVar}\" />");

            // Left operand: GetEntityProperty -> SelectFirstNonNull
            activities.Add(EmitGetEntityProperty(entityName, formula.LeftField, leftRawVar, exprTargetType));
            activities.Add(EmitEvaluateExpression(
                "SelectFirstNonNull",
                $"[New Object() {{ {leftRawVar} }}]",
                exprTargetType,
                leftSelectedVar));

            // Right operand: Field, XrmTimeSpan, or Literal -> SelectFirstNonNull
            string rightRawVar;
            if (!string.IsNullOrWhiteSpace(formula.RightField))
            {
                rightRawVar = nextVar();
                variables.Add($"<Variable x:TypeArguments=\"x:Object\" Name=\"{rightRawVar}\" />");
                activities.Add(EmitGetEntityProperty(entityName, formula.RightField!, rightRawVar, exprTargetType));
            }
            else if (formula.RightTimeSpan != null)
            {
                var ts = formula.RightTimeSpan;
                rightRawVar = nextVar();
                variables.Add(
                    $"<Variable x:TypeArguments=\"mxsw:XrmTimeSpan\" Name=\"{rightRawVar}\">" +
                    "<Variable.Default><Literal x:TypeArguments=\"mxsw:XrmTimeSpan\">" +
                    $"<mxsw:XrmTimeSpan Days=\"{ts.Days}\" Hours=\"{ts.Hours}\" Minutes=\"{ts.Minutes}\" Months=\"{ts.Months}\" Years=\"{ts.Years}\" />" +
                    "</Literal></Variable.Default></Variable>");
            }
            else if (formula.RightLiteral != null)
            {
                rightRawVar = EmitTypedValueEvaluation(
                    formula.RightLiteral,
                    inCondition: false, // CreateCrmType inside formula always carries concrete TargetType (verified B07)
                    nextVar,
                    variables,
                    activities);
            }
            else
            {
                throw new InvalidOperationException($"Formula on '{formula.LeftField}' has no right operand.");
            }

            activities.Add(EmitEvaluateExpression(
                "SelectFirstNonNull",
                $"[New Object() {{ {rightRawVar} }}]",
                exprTargetType,
                rightSelectedVar));

            var opName = formula.Operator switch
            {
                BusinessRuleFormulaOperator.Add => "Add",
                BusinessRuleFormulaOperator.Subtract => "Subtract",
                BusinessRuleFormulaOperator.Multiply => "Multiply",
                BusinessRuleFormulaOperator.Divide => "Divide",
                _ => throw new InvalidOperationException($"Unsupported formula operator '{formula.Operator}'.")
            };

            activities.Add(EmitEvaluateExpression(
                opName,
                $"[New Object() {{ {leftSelectedVar}, {rightSelectedVar} }}]",
                exprTargetType,
                resultVar));

            return resultVar;
        }

        private static string EmitGetEntityProperty(string entityName, string field, string valueVar, string? targetType)
        {
            var tt = targetType == null
                ? "<mxswa:ReferenceLiteral x:TypeArguments=\"s:Type\"><x:Null /></mxswa:ReferenceLiteral>"
                : $"<mxswa:ReferenceLiteral x:TypeArguments=\"s:Type\" Value=\"{targetType}\" />";
            return $"<mxswa:GetEntityProperty Attribute=\"{XmlAttr(field)}\" Entity=\"[InputEntities(&quot;primaryEntity&quot;)]\" EntityName=\"{XmlAttr(entityName)}\" Value=\"[{valueVar}]\">" +
                   $"<mxswa:GetEntityProperty.TargetType><InArgument x:TypeArguments=\"s:Type\">{tt}</InArgument></mxswa:GetEntityProperty.TargetType>" +
                   "</mxswa:GetEntityProperty>";
        }

        private static string EmitEvaluateExpression(
            string expressionOperator,
            string parametersExpr,
            string? targetType,
            string resultVar,
            string resultTypeArg = "x:Object")
        {
            var tt = targetType == null
                ? "<mxswa:ReferenceLiteral x:TypeArguments=\"s:Type\"><x:Null /></mxswa:ReferenceLiteral>"
                : $"<mxswa:ReferenceLiteral x:TypeArguments=\"s:Type\" Value=\"{targetType}\" />";
            return $"<mxswa:ActivityReference AssemblyQualifiedName=\"{EvaluateExpressionAsm}\" DisplayName=\"EvaluateExpression\">" +
                   "<mxswa:ActivityReference.Arguments>" +
                   $"<InArgument x:TypeArguments=\"x:String\" x:Key=\"ExpressionOperator\">{expressionOperator}</InArgument>" +
                   $"<InArgument x:TypeArguments=\"s:Object[]\" x:Key=\"Parameters\">{XmlText(parametersExpr)}</InArgument>" +
                   $"<InArgument x:TypeArguments=\"s:Type\" x:Key=\"TargetType\">{tt}</InArgument>" +
                   $"<OutArgument x:TypeArguments=\"{resultTypeArg}\" x:Key=\"Result\">[{resultVar}]</OutArgument>" +
                   "</mxswa:ActivityReference.Arguments>" +
                   "</mxswa:ActivityReference>";
        }

        private static string EmitEvaluateCondition(string conditionOperator, string operandVar, string? paramVar, string resultVar)
        {
            var paramElement = paramVar == null
                ? "<x:Null x:Key=\"Parameters\" />"
                : $"<InArgument x:TypeArguments=\"s:Object[]\" x:Key=\"Parameters\">[New Object() {{ {paramVar} }}]</InArgument>";
            return $"<mxswa:ActivityReference AssemblyQualifiedName=\"{EvaluateConditionAsm}\" DisplayName=\"EvaluateCondition\">" +
                   "<mxswa:ActivityReference.Arguments>" +
                   $"<InArgument x:TypeArguments=\"mxsq:ConditionOperator\" x:Key=\"ConditionOperator\">{conditionOperator}</InArgument>" +
                   paramElement +
                   $"<InArgument x:TypeArguments=\"x:Object\" x:Key=\"Operand\">[{operandVar}]</InArgument>" +
                   $"<OutArgument x:TypeArguments=\"x:Boolean\" x:Key=\"Result\">[{resultVar}]</OutArgument>" +
                   "</mxswa:ActivityReference.Arguments>" +
                   "</mxswa:ActivityReference>";
        }

        private static string EmitEvaluateLogicalCondition(string logicalOp, string leftVar, string rightVar, string resultVar) =>
            $"<mxswa:ActivityReference AssemblyQualifiedName=\"{EvaluateLogicalConditionAsm}\" DisplayName=\"EvaluateLogicalCondition\">" +
            "<mxswa:ActivityReference.Arguments>" +
            $"<InArgument x:TypeArguments=\"mxsq:LogicalOperator\" x:Key=\"LogicalOperator\">{logicalOp}</InArgument>" +
            $"<InArgument x:TypeArguments=\"x:Boolean\" x:Key=\"LeftOperand\">[{leftVar}]</InArgument>" +
            $"<InArgument x:TypeArguments=\"x:Boolean\" x:Key=\"RightOperand\">[{rightVar}]</InArgument>" +
            $"<OutArgument x:TypeArguments=\"x:Boolean\" x:Key=\"Result\">[{resultVar}]</OutArgument>" +
            "</mxswa:ActivityReference.Arguments>" +
            "</mxswa:ActivityReference>";

        private static string EmitConditionBranch(string branchName, string conditionExpr, string thenActivitiesXaml, string? description)
        {
            var descElement = string.IsNullOrWhiteSpace(description)
                ? ""
                : $"<x:String x:Key=\"Description\">{XmlText(description!)}</x:String>";

            return $"<mxswa:ActivityReference AssemblyQualifiedName=\"{ConditionBranchAsm}\" DisplayName=\"{branchName}\">" +
                   "<mxswa:ActivityReference.Arguments>" +
                   $"<InArgument x:TypeArguments=\"x:Boolean\" x:Key=\"Condition\">{conditionExpr}</InArgument>" +
                   "</mxswa:ActivityReference.Arguments>" +
                   "<mxswa:ActivityReference.Properties>" +
                   $"<mxswa:ActivityReference x:Key=\"Then\" AssemblyQualifiedName=\"{CompositeAsm}\" DisplayName=\"{branchName}\">" +
                   "<mxswa:ActivityReference.Properties>" +
                   "<sco:Collection x:TypeArguments=\"Variable\" x:Key=\"Variables\" />" +
                   $"<sco:Collection x:TypeArguments=\"Activity\" x:Key=\"Activities\">{thenActivitiesXaml}</sco:Collection>" +
                   "</mxswa:ActivityReference.Properties>" +
                   "</mxswa:ActivityReference>" +
                   "<x:Null x:Key=\"Else\" />" +
                   descElement +
                   "</mxswa:ActivityReference.Properties>" +
                   "</mxswa:ActivityReference>";
        }

        internal static string GetClrTargetType(BusinessRuleValueType type) => type switch
        {
            BusinessRuleValueType.String or BusinessRuleValueType.Memo => "x:String",
            BusinessRuleValueType.Boolean => "x:Boolean",
            BusinessRuleValueType.Integer or BusinessRuleValueType.BigInt => "x:Int32",
            BusinessRuleValueType.Decimal => "x:Decimal",
            BusinessRuleValueType.Float => "x:Double",
            BusinessRuleValueType.Money => "mxs:Money",
            BusinessRuleValueType.DateOnly or BusinessRuleValueType.DateTime => "s:DateTime",
            BusinessRuleValueType.Picklist or BusinessRuleValueType.State or BusinessRuleValueType.Status => "mxs:OptionSetValue",
            BusinessRuleValueType.Lookup or BusinessRuleValueType.Customer or BusinessRuleValueType.Owner => "mxs:EntityReference",
            _ => "x:Object"
        };

        private static (string WorkflowPropertyType, string TargetType) GetCreateCrmTypeSpec(BusinessRuleValueType type) => type switch
        {
            BusinessRuleValueType.String or BusinessRuleValueType.Memo => ("String", "x:String"),
            BusinessRuleValueType.Boolean => ("Boolean", "x:Boolean"),
            BusinessRuleValueType.Integer or BusinessRuleValueType.BigInt => ("Integer", "x:Int32"),
            BusinessRuleValueType.Decimal => ("Decimal", "x:Decimal"),
            BusinessRuleValueType.Float => ("Float", "x:Double"),
            BusinessRuleValueType.Money => ("Money", "mxs:Money"),
            BusinessRuleValueType.DateOnly or BusinessRuleValueType.DateTime => ("DateTime", "s:DateTime"),
            BusinessRuleValueType.Picklist or BusinessRuleValueType.State or BusinessRuleValueType.Status => ("OptionSetValue", "mxs:OptionSetValue"),
            _ => throw new InvalidOperationException($"Type '{type}' cannot be emitted as scalar CreateCrmType.")
        };

        internal static string EncodeLookupDisplayName(string? name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            // Verified against DKBR-A05, DKBR-B04, DKBR-B09, DKBR-GEN-02:
            // Space -> &#160; and comma -> &#44; inside the EntityReference name literal.
            return name
                .Replace(",", "&#44;", StringComparison.Ordinal)
                .Replace(" ", "&#160;", StringComparison.Ordinal);
        }

        private static bool HasAnyAction(List<ResolvedBranch> branches, Func<ResolvedAction, bool> predicate) =>
            branches.Any(b => HasAnyActionInList(b.Actions, predicate));

        private static bool HasAnyActionInList(List<ResolvedAction> actions, Func<ResolvedAction, bool> predicate) =>
            actions.Any(a => predicate(a) || HasAnyActionInList(a.ChildActions, predicate));

        private static bool HasAnyTimeSpan(List<ResolvedBranch> branches) =>
            branches.Any(b =>
                b.Conditions.Any(c => c.Formula?.RightTimeSpan != null) ||
                HasAnyActionInList(b.Actions, a => a.Formula?.RightTimeSpan != null));

        private static string VbString(string s) => s.Replace("\"", "\"\"", StringComparison.Ordinal);

        private static string XmlAttr(string s) => SecurityElement.Escape(s) ?? "";

        private static string XmlText(string s) => s
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
    }
}
