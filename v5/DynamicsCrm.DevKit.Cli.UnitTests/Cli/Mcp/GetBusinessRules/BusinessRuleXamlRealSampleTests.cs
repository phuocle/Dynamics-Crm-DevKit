using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetBusinessRules;

[TestClass]
public sealed class BusinessRuleXamlRealSampleTests
{
    private const string S03SetFieldRequiredLevelXaml = """
        <Activity x:Class="XrmWorkflow81bcf326249fed1183ff0022482ae716" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:mcwc="clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mva="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxsq="clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk.Query, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:s="clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:srs="clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:this="clr-namespace:" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <x:Members>
            <x:Property Name="InputEntities" Type="InArgument(scg:IDictionary(x:String, mxs:Entity))" />
            <x:Property Name="CreatedEntities" Type="InArgument(scg:IDictionary(x:String, mxs:Entity))" />
          </x:Members>
          <mxswa:Workflow>
            <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionSequence, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionStep1">
              <mxswa:ActivityReference.Arguments>
                <InArgument x:TypeArguments="x:Boolean" x:Key="Wait">False</InArgument>
              </mxswa:ActivityReference.Arguments>
              <mxswa:ActivityReference.Properties>
                <sco:Collection x:TypeArguments="Variable" x:Key="Variables">
                  <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_condition" />
                  <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_1" />
                </sco:Collection>
                <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                  <mxswa:GetEntityProperty Attribute="mspp_type" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="mspp_pagetemplate" Value="[ConditionBranchStep2_1]">
                    <mxswa:GetEntityProperty.TargetType>
                      <InArgument x:TypeArguments="s:Type"><mxswa:ReferenceLiteral x:TypeArguments="s:Type"><x:Null /></mxswa:ReferenceLiteral></InArgument>
                    </mxswa:GetEntityProperty.TargetType>
                  </mxswa:GetEntityProperty>
                  <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
                    <mxswa:ActivityReference.Arguments>
                      <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">Null</InArgument>
                      <x:Null x:Key="Parameters" />
                      <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_1]</InArgument>
                      <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_condition]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                  </mxswa:ActivityReference>
                  <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
                    <mxswa:ActivityReference.Arguments>
                      <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[ConditionBranchStep2_condition]</InArgument>
                    </mxswa:ActivityReference.Arguments>
                    <mxswa:ActivityReference.Properties>
                      <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
                        <mxswa:ActivityReference.Properties>
                          <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
                          <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                            <Sequence DisplayName="SetAttributeValueStep1">
                              <Sequence.Variables>
                                <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep1_1" />
                              </Sequence.Variables>
                              <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;mspp_pagetemplate&quot;)]" />
                              <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                              <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                                <mxswa:ActivityReference.Arguments>
                                  <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
                                  <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.OptionSetValue, "756150000", "Picklist" }]</InArgument>
                                  <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="mxs:OptionSetValue" /></InArgument>
                                  <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep1_1]</OutArgument>
                                </mxswa:ActivityReference.Arguments>
                              </mxswa:ActivityReference>
                              <mxswa:SetEntityProperty Attribute="mspp_type" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="mspp_pagetemplate" Value="[SetAttributeValueStep1_1]" />
                              <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep1" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="mspp_pagetemplate" />
                              <Assign x:TypeArguments="mxs:Entity" To="[InputEntities(&quot;primaryEntity&quot;)]" Value="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" />
                            </Sequence>
                            <Sequence DisplayName="SetVisibilityStep2">
                              <mcwc:SetVisibility ControlId="mspp_rewriteurl" ControlType="standard" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="mspp_pagetemplate" IsVisible="True" />
                            </Sequence>
                            <Sequence DisplayName="SetVisibilityStep3">
                              <mcwc:SetVisibility ControlId="mspp_webtemplateid" ControlType="standard" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="mspp_pagetemplate" IsVisible="False" />
                            </Sequence>
                            <Sequence DisplayName="SetVisibilityStep4">
                              <mcwc:SetVisibility ControlId="mspp_usewebsiteheaderandfooter" ControlType="standard" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="mspp_pagetemplate" IsVisible="False" />
                            </Sequence>
                            <Sequence DisplayName="SetFieldRequiredLevelStep5">
                              <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;mspp_pagetemplate&quot;)]" />
                              <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                              <mcwc:SetFieldRequiredLevel ControlId="mspp_rewriteurl" ControlType="standard" DisplayName="SetFieldRequiredLevelStep5" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="mspp_pagetemplate" RequiredLevel="Required" />
                            </Sequence>
                            <Sequence DisplayName="SetFieldRequiredLevelStep6">
                              <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;mspp_pagetemplate&quot;)]" />
                              <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                              <mcwc:SetFieldRequiredLevel ControlId="mspp_webtemplateid" ControlType="standard" DisplayName="SetFieldRequiredLevelStep6" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="mspp_pagetemplate" RequiredLevel="None" />
                            </Sequence>
                          </sco:Collection>
                        </mxswa:ActivityReference.Properties>
                      </mxswa:ActivityReference>
                      <x:Null x:Key="Else" />
                      <x:String x:Key="Description"></x:String>
                    </mxswa:ActivityReference.Properties>
                  </mxswa:ActivityReference>
                </sco:Collection>
                <x:Boolean x:Key="ContainsElseBranch">False</x:Boolean>
              </mxswa:ActivityReference.Properties>
            </mxswa:ActivityReference>
          </mxswa:Workflow>
        </Activity>
        """;

    private const string DkbrA03BusinessRequiredXaml = """
        <Activity x:Class="XrmWorkflow00000000000000000000000000000000" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:mcwc="clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mva="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxsq="clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk.Query, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:s="clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:srs="clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:this="clr-namespace:" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
         <mxswa:Workflow>
          <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionSequence, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionStep1">
           <mxswa:ActivityReference.Arguments>
            <InArgument x:TypeArguments="x:Boolean" x:Key="Wait">False</InArgument>
           </mxswa:ActivityReference.Arguments>
           <mxswa:ActivityReference.Properties>
            <sco:Collection x:TypeArguments="Variable" x:Key="Variables">
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_condition" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_1" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_2" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="True" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep3_1" />
            </sco:Collection>
            <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
             <mxswa:GetEntityProperty Attribute="v4_optionset" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_1]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.OptionSetValue, "100000001", "Picklist" }]</InArgument>
               <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="mxs:OptionSetValue" /></InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_2]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">Equal</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_2 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_1]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_condition]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[ConditionBranchStep2_condition]</InArgument>
              </mxswa:ActivityReference.Arguments>
              <mxswa:ActivityReference.Properties>
               <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
                <mxswa:ActivityReference.Properties>
                 <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
                 <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                  <Sequence DisplayName="SetFieldRequiredLevelStep1: SET BUSINESS REQUIRED v4_datetime">
                   <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;account&quot;)]" />
                   <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                   <mcwc:SetFieldRequiredLevel ControlId="v4_datetime" ControlType="standard" DisplayName="SetFieldRequiredLevelStep1" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" RequiredLevel="Required" />
                  </Sequence>
                 </sco:Collection>
                </mxswa:ActivityReference.Properties>
               </mxswa:ActivityReference>
               <x:Null x:Key="Else" />
              </mxswa:ActivityReference.Properties>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, "true" }]</InArgument>
               <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="x:Boolean" /></InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep3_1]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep3">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[True]</InArgument>
              </mxswa:ActivityReference.Arguments>
              <mxswa:ActivityReference.Properties>
               <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep3">
                <mxswa:ActivityReference.Properties>
                 <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
                 <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                  <Sequence DisplayName="SetFieldRequiredLevelStep2: ET NOT BUSINESS REQUIRED v4_datetime">
                   <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;account&quot;)]" />
                   <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                   <mcwc:SetFieldRequiredLevel ControlId="v4_datetime" ControlType="standard" DisplayName="SetFieldRequiredLevelStep2" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" RequiredLevel="None" />
                  </Sequence>
                 </sco:Collection>
                </mxswa:ActivityReference.Properties>
               </mxswa:ActivityReference>
               <x:Null x:Key="Else" />
              </mxswa:ActivityReference.Properties>
             </mxswa:ActivityReference>
            </sco:Collection>
            <x:Boolean x:Key="ContainsElseBranch">False</x:Boolean>
           </mxswa:ActivityReference.Properties>
          </mxswa:ActivityReference>
         </mxswa:Workflow>
        </Activity>
        """;

    private const string DkbrA04ShowErrorXaml = """
        <Activity x:Class="XrmWorkflow00000000000000000000000000000000" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:mcwc="clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mcwo="clr-namespace:Microsoft.Crm.Workflow.ObjectModel;assembly=Microsoft.Crm, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mva="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxsq="clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk.Query, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:s="clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:srs="clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:this="clr-namespace:" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
         <mxswa:Workflow>
          <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionSequence, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionStep1">
           <mxswa:ActivityReference.Arguments>
            <InArgument x:TypeArguments="x:Boolean" x:Key="Wait">False</InArgument>
           </mxswa:ActivityReference.Arguments>
           <mxswa:ActivityReference.Properties>
            <sco:Collection x:TypeArguments="Variable" x:Key="Variables">
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_condition" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_1" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_2" />
            </sco:Collection>
            <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
             <mxswa:GetEntityProperty Attribute="v4_integer" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_1]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Integer, "100" }]</InArgument>
               <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="x:Int32" /></InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_2]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">GreaterThan</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_2 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_1]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_condition]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[ConditionBranchStep2_condition]</InArgument>
              </mxswa:ActivityReference.Arguments>
              <mxswa:ActivityReference.Properties>
               <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
                <mxswa:ActivityReference.Properties>
                 <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
                 <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                  <Sequence DisplayName="SetMessageStep1: SHOW ERROR ON v4_integer">
                   <mcwc:SetMessage ControlId="v4_integer" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Level="[Nothing]">
                    <mcwc:SetMessage.StepLabels>
                     <mcwo:StepLabel Description="Giá trị &quot;Integer&quot; phải ≤ 100 &amp; &lt;hợp lệ&gt;" LabelId="5ce8a260-873f-40c4-9e62-c9a1774a8f4b" LanguageCode="1033" />
                    </mcwc:SetMessage.StepLabels>
                   </mcwc:SetMessage>
                  </Sequence>
                 </sco:Collection>
                </mxswa:ActivityReference.Properties>
               </mxswa:ActivityReference>
               <x:Null x:Key="Else" />
              </mxswa:ActivityReference.Properties>
             </mxswa:ActivityReference>
            </sco:Collection>
            <x:Boolean x:Key="ContainsElseBranch">False</x:Boolean>
           </mxswa:ActivityReference.Properties>
          </mxswa:ActivityReference>
         </mxswa:Workflow>
        </Activity>
        """;

    private const string DkbrA10RecommendationXaml = """
        <Activity x:Class="XrmWorkflow00000000000000000000000000000000" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:mcwc="clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mcwo="clr-namespace:Microsoft.Crm.Workflow.ObjectModel;assembly=Microsoft.Crm, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mva="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxsq="clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk.Query, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:s="clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:srs="clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:this="clr-namespace:" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
         <mxswa:Workflow>
          <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionSequence, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionStep1">
           <mxswa:ActivityReference.Arguments>
            <InArgument x:TypeArguments="x:Boolean" x:Key="Wait">False</InArgument>
           </mxswa:ActivityReference.Arguments>
           <mxswa:ActivityReference.Properties>
            <sco:Collection x:TypeArguments="Variable" x:Key="Variables">
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_condition" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_1" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_2" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_3" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_4" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_5" />
            </sco:Collection>
            <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
             <mxswa:GetEntityProperty Attribute="v4_optionset" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_2]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.OptionSetValue, "100000000", "Picklist" }]</InArgument>
               <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="mxs:OptionSetValue" /></InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_3]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">Equal</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_3 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_2]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_1]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:GetEntityProperty Attribute="v4_memo" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_5]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">Null</InArgument>
               <x:Null x:Key="Parameters" />
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_5]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_4]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep2_1]</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep2_4]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_condition]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[ConditionBranchStep2_condition]</InArgument>
              </mxswa:ActivityReference.Arguments>
              <mxswa:ActivityReference.Properties>
               <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
                <mxswa:ActivityReference.Properties>
                 <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
                 <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                  <Sequence DisplayName="SetMessageStep1: RECOMMENDATION ON v4_memo">
                   <mcwc:SetMessage ControlId="v4_memo" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Level="RECOMMENDATION">
                    <mcwc:SetMessage.Activities>
                     <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ActionComposite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ActionStep5: Action step">
                      <mxswa:ActivityReference.Properties>
                       <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
                       <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                        <Sequence DisplayName="SetAttributeValueStep1: SET v4_memo TO &quot;VIP account&quot;">
                         <Sequence.Variables>
                          <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep1_1" />
                         </Sequence.Variables>
                         <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;account&quot;)]" />
                         <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                         <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                          <mxswa:ActivityReference.Arguments>
                           <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
                           <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, "VIP account", "String" }]</InArgument>
                           <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="x:String" /></InArgument>
                           <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep1_1]</OutArgument>
                          </mxswa:ActivityReference.Arguments>
                         </mxswa:ActivityReference>
                         <mxswa:SetEntityProperty Attribute="v4_memo" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" Value="[SetAttributeValueStep1_1]" />
                         <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep1" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" />
                         <Assign x:TypeArguments="mxs:Entity" To="[InputEntities(&quot;primaryEntity&quot;)]" Value="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" />
                        </Sequence>
                        <Sequence DisplayName="SetAttributeValueStep2: SET v4_boolean TO Yes">
                         <Sequence.Variables>
                          <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep2_1" />
                         </Sequence.Variables>
                         <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;account&quot;)]" />
                         <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                         <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                          <mxswa:ActivityReference.Arguments>
                           <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
                           <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, "1" }]</InArgument>
                           <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="x:Boolean" /></InArgument>
                           <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep2_1]</OutArgument>
                          </mxswa:ActivityReference.Arguments>
                         </mxswa:ActivityReference>
                         <mxswa:SetEntityProperty Attribute="v4_boolean" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" Value="[SetAttributeValueStep2_1]" />
                         <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep2" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" />
                         <Assign x:TypeArguments="mxs:Entity" To="[InputEntities(&quot;primaryEntity&quot;)]" Value="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" />
                        </Sequence>
                       </sco:Collection>
                       <sco:Collection x:TypeArguments="mcwo:StepLabel" x:Key="StepLabels">
                        <mcwo:StepLabel Description="Account Category A nên có ghi chú" LabelId="e2653279-ffc2-4d58-a3bf-10d95770bf4d" LanguageCode="1033" />
                       </sco:Collection>
                       <x:Null x:Key="ActionId" />
                       <x:Int32 x:Key="ActionType">4</x:Int32>
                       <s:Guid x:Key="ProcessId">80e8646c-efd0-4bd9-bf1c-13028752c8e2</s:Guid>
                       <x:String x:Key="UniqueName">id_dc532aab9cfe4e689dfe69b532662eeeActionStep</x:String>
                       <x:Null x:Key="TriggerEvents" />
                       <x:Null x:Key="ActionControl" />
                      </mxswa:ActivityReference.Properties>
                     </mxswa:ActivityReference>
                    </mcwc:SetMessage.Activities>
                    <mcwc:SetMessage.StepLabels>
                     <mcwo:StepLabel Description="Thêm ghi chú" LabelId="65607e32-7327-47e2-947e-db0caa862946" LanguageCode="1033" />
                    </mcwc:SetMessage.StepLabels>
                   </mcwc:SetMessage>
                  </Sequence>
                 </sco:Collection>
                </mxswa:ActivityReference.Properties>
               </mxswa:ActivityReference>
               <x:Null x:Key="Else" />
              </mxswa:ActivityReference.Properties>
             </mxswa:ActivityReference>
            </sco:Collection>
            <x:Boolean x:Key="ContainsElseBranch">False</x:Boolean>
           </mxswa:ActivityReference.Properties>
          </mxswa:ActivityReference>
         </mxswa:Workflow>
        </Activity>
        """;

    private const string DkbrA07FormulaXaml = """
        <Activity x:Class="XrmWorkflow00000000000000000000000000000000" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:mcwc="clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mva="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxsq="clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk.Query, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxsw="clr-namespace:Microsoft.Xrm.Sdk.Workflow;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:s="clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:srs="clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:this="clr-namespace:" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
         <mxswa:Workflow>
          <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionSequence, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionStep1">
           <mxswa:ActivityReference.Arguments>
            <InArgument x:TypeArguments="x:Boolean" x:Key="Wait">False</InArgument>
           </mxswa:ActivityReference.Arguments>
           <mxswa:ActivityReference.Properties>
            <sco:Collection x:TypeArguments="Variable" x:Key="Variables">
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_condition" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_1" />
            </sco:Collection>
            <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
             <mxswa:GetEntityProperty Attribute="v4_dateonly" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_1]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">NotNull</InArgument>
               <x:Null x:Key="Parameters" />
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_1]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_condition]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[ConditionBranchStep2_condition]</InArgument>
              </mxswa:ActivityReference.Arguments>
              <mxswa:ActivityReference.Properties>
               <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
                <mxswa:ActivityReference.Properties>
                 <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
                 <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                  <Sequence DisplayName="SetAttributeValueStep1: SET lastusedincampaign TO account.v4_dateonly + 7 (days)">
                   <Sequence.Variables>
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep1_1" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep1_2" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep1_3" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep1_4" />
                    <Variable x:TypeArguments="mxsw:XrmTimeSpan" Name="SetAttributeValueStep1_5">
                     <Variable.Default>
                      <Literal x:TypeArguments="mxsw:XrmTimeSpan">
                       <mxsw:XrmTimeSpan Days="7" Hours="0" Minutes="0" Months="0" Years="0" />
                      </Literal>
                     </Variable.Default>
                    </Variable>
                   </Sequence.Variables>
                   <mxswa:GetEntityProperty Attribute="v4_dateonly" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[SetAttributeValueStep1_3]" />
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">SelectFirstNonNull</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep1_3 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep1_2]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">SelectFirstNonNull</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep1_5 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep1_4]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">Add</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep1_2, SetAttributeValueStep1_4 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep1_1]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:SetEntityProperty Attribute="lastusedincampaign" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" Value="[SetAttributeValueStep1_1]" />
                   <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep1" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" />
                  </Sequence>
                  <Sequence DisplayName="SetAttributeValueStep2: SET v4_integer TO account.numberofemployees + 10">
                   <Sequence.Variables>
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep2_1" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep2_2" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep2_3" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep2_4" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep2_5" />
                   </Sequence.Variables>
                   <mxswa:GetEntityProperty Attribute="numberofemployees" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[SetAttributeValueStep2_3]" />
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">SelectFirstNonNull</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep2_3 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep2_2]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Integer, "10" }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep2_5]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">SelectFirstNonNull</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep2_5 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep2_4]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">Add</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep2_2, SetAttributeValueStep2_4 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep2_1]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:SetEntityProperty Attribute="v4_integer" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" Value="[SetAttributeValueStep2_1]" />
                   <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep2" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" />
                  </Sequence>
                  <Sequence DisplayName="SetAttributeValueStep3: SET v4_money TO account.creditlimit * 2">
                   <Sequence.Variables>
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep3_1" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep3_2" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep3_3" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep3_4" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep3_5" />
                   </Sequence.Variables>
                   <mxswa:GetEntityProperty Attribute="creditlimit" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[SetAttributeValueStep3_3]" />
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">SelectFirstNonNull</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep3_3 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep3_2]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Money, "2" }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep3_5]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">SelectFirstNonNull</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep3_5 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep3_4]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">Multiply</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep3_2, SetAttributeValueStep3_4 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep3_1]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:SetEntityProperty Attribute="v4_money" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" Value="[SetAttributeValueStep3_1]" />
                   <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep3" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" />
                  </Sequence>
                  <Sequence DisplayName="SetAttributeValueStep4: SET v4_double TO account.v4_decimal / 4">
                   <Sequence.Variables>
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep4_1" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep4_2" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep4_3" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep4_4" />
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep4_5" />
                   </Sequence.Variables>
                   <mxswa:GetEntityProperty Attribute="v4_decimal" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[SetAttributeValueStep4_3]" />
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">SelectFirstNonNull</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep4_3 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep4_2]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Decimal, "4" }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep4_5]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">SelectFirstNonNull</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep4_5 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep4_4]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
                    <mxswa:ActivityReference.Arguments>
                     <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">Divide</InArgument>
                     <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { SetAttributeValueStep4_2, SetAttributeValueStep4_4 }]</InArgument>
                     <OutArgument x:TypeArguments="x:Object" x:Key="Result">[SetAttributeValueStep4_1]</OutArgument>
                    </mxswa:ActivityReference.Arguments>
                   </mxswa:ActivityReference>
                   <mxswa:SetEntityProperty Attribute="v4_double" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" Value="[SetAttributeValueStep4_1]" />
                   <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep4" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" />
                  </Sequence>
                 </sco:Collection>
                </mxswa:ActivityReference.Properties>
               </mxswa:ActivityReference>
               <x:Null x:Key="Else" />
              </mxswa:ActivityReference.Properties>
             </mxswa:ActivityReference>
            </sco:Collection>
            <x:Boolean x:Key="ContainsElseBranch">False</x:Boolean>
           </mxswa:ActivityReference.Properties>
          </mxswa:ActivityReference>
         </mxswa:Workflow>
        </Activity>
        """;

    private const string DkbrA08ClearValueXaml = """
        <Activity x:Class="XrmWorkflow00000000000000000000000000000000" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:mcwc="clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mva="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxsq="clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk.Query, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:s="clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:srs="clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:this="clr-namespace:" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
         <mxswa:Workflow>
          <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionSequence, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionStep1">
           <mxswa:ActivityReference.Arguments>
            <InArgument x:TypeArguments="x:Boolean" x:Key="Wait">False</InArgument>
           </mxswa:ActivityReference.Arguments>
           <mxswa:ActivityReference.Properties>
            <sco:Collection x:TypeArguments="Variable" x:Key="Variables">
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_condition" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_1" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_2" />
            </sco:Collection>
            <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
             <mxswa:GetEntityProperty Attribute="v4_boolean" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_1]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, "0" }]</InArgument>
               <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="x:Boolean" /></InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_2]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">Equal</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_2 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_1]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_condition]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[ConditionBranchStep2_condition]</InArgument>
              </mxswa:ActivityReference.Arguments>
              <mxswa:ActivityReference.Properties>
               <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
                <mxswa:ActivityReference.Properties>
                 <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
                 <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                  <Sequence DisplayName="SetAttributeValueStep1: CLEAR v4_memo">
                   <Sequence.Variables>
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep1_1" />
                   </Sequence.Variables>
                   <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;account&quot;)]" />
                   <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                   <mxswa:SetEntityProperty Attribute="v4_memo" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" Value="[SetAttributeValueStep1_1]" />
                   <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep1" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" />
                   <Assign x:TypeArguments="mxs:Entity" To="[InputEntities(&quot;primaryEntity&quot;)]" Value="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" />
                  </Sequence>
                  <Sequence DisplayName="SetAttributeValueStep2: CLEAR v4_lookup">
                   <Sequence.Variables>
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep2_1" />
                   </Sequence.Variables>
                   <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;account&quot;)]" />
                   <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                   <mxswa:SetEntityProperty Attribute="v4_lookup" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" Value="[SetAttributeValueStep2_1]" />
                   <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep2" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" />
                   <Assign x:TypeArguments="mxs:Entity" To="[InputEntities(&quot;primaryEntity&quot;)]" Value="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" />
                  </Sequence>
                  <Sequence DisplayName="SetAttributeValueStep3: CLEAR v4_datetime">
                   <Sequence.Variables>
                    <Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep3_1" />
                   </Sequence.Variables>
                   <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;account&quot;)]" />
                   <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
                   <mxswa:SetEntityProperty Attribute="v4_datetime" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" Value="[SetAttributeValueStep3_1]" />
                   <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep3" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="account" />
                   <Assign x:TypeArguments="mxs:Entity" To="[InputEntities(&quot;primaryEntity&quot;)]" Value="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" />
                  </Sequence>
                 </sco:Collection>
                </mxswa:ActivityReference.Properties>
               </mxswa:ActivityReference>
               <x:Null x:Key="Else" />
              </mxswa:ActivityReference.Properties>
             </mxswa:ActivityReference>
            </sco:Collection>
            <x:Boolean x:Key="ContainsElseBranch">False</x:Boolean>
           </mxswa:ActivityReference.Properties>
          </mxswa:ActivityReference>
         </mxswa:Workflow>
        </Activity>
        """;

    private const string DkbrB01TextOperatorsXaml = """
        <Activity x:Class="XrmWorkflow00000000000000000000000000000000" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:mcwc="clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mva="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxsq="clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk.Query, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:s="clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:srs="clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:this="clr-namespace:" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
         <mxswa:Workflow>
          <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionSequence, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionStep1">
           <mxswa:ActivityReference.Arguments>
            <InArgument x:TypeArguments="x:Boolean" x:Key="Wait">False</InArgument>
           </mxswa:ActivityReference.Arguments>
           <mxswa:ActivityReference.Properties>
            <sco:Collection x:TypeArguments="Variable" x:Key="Variables">
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_condition" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_1" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_2" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_3" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_4" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_5" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_6" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_7" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_8" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_9" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_10" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_11" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_12" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_13" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_14" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_15" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_16" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_17" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_18" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_19" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_20" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_21" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_22" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_23" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_24" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_25" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_26" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_27" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_28" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_29" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_30" />
             <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_31" />
             <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_32" />
            </sco:Collection>
            <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
             <mxswa:GetEntityProperty Attribute="v4_string" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_9]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, "B", "String" }]</InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_10]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">NotEqual</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_10 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_9]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_8]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:GetEntityProperty Attribute="v4_string" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_12]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, "C", "String" }]</InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_13]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">Contains</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_13 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_12]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_11]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep2_8]</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep2_11]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_7]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:GetEntityProperty Attribute="v4_string" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_15]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, "D", "String" }]</InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_16]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">DoesNotContain</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_16 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_15]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_14]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep2_7]</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep2_14]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_6]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:GetEntityProperty Attribute="v4_string" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_18]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, "E", "String" }]</InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_19]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">BeginsWith</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_19 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_18]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_17]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep2_6]</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep2_17]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_5]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:GetEntityProperty Attribute="v4_string" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_21]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, "F", "String" }]</InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_22]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">DoesNotBeginWith</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_22 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_21]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_20]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep2_5]</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep2_20]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_4]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:GetEntityProperty Attribute="v4_string" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_24]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, "G", "String" }]</InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_25]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">EndsWith</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_25 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_24]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_23]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep2_4]</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep2_23]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_3]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:GetEntityProperty Attribute="v4_string" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_27]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, "H", "String" }]</InArgument>
               <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep2_28]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">DoesNotEndWith</InArgument>
               <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep2_28 }]</InArgument>
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_27]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_26]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep2_3]</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep2_26]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_2]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:GetEntityProperty Attribute="v4_memo" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_30]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">NotNull</InArgument>
               <x:Null x:Key="Parameters" />
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_30]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_29]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep2_2]</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep2_29]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_1]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:GetEntityProperty Attribute="emailaddress1" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_32]" />
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">Null</InArgument>
               <x:Null x:Key="Parameters" />
               <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_32]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_31]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep2_1]</InArgument>
               <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep2_31]</InArgument>
               <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_condition]</OutArgument>
              </mxswa:ActivityReference.Arguments>
             </mxswa:ActivityReference>
             <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
              <mxswa:ActivityReference.Arguments>
               <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[ConditionBranchStep2_condition]</InArgument>
              </mxswa:ActivityReference.Arguments>
              <mxswa:ActivityReference.Properties>
               <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep2">
                <mxswa:ActivityReference.Properties>
                 <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
                 <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                  <Sequence DisplayName="SetDisplayModeStep1: LOCK v4_string">
                   <mcwc:SetDisplayMode ControlId="v4_string" ControlType="standard" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" IsReadOnly="True" />
                  </Sequence>
                 </sco:Collection>
                </mxswa:ActivityReference.Properties>
               </mxswa:ActivityReference>
               <x:Null x:Key="Else" />
              </mxswa:ActivityReference.Properties>
             </mxswa:ActivityReference>
            </sco:Collection>
            <x:Boolean x:Key="ContainsElseBranch">False</x:Boolean>
           </mxswa:ActivityReference.Properties>
          </mxswa:ActivityReference>
         </mxswa:Workflow>
        </Activity>
        """;

    [TestMethod]
    public void Decompile_S03_SetFieldRequiredLevel_ReturnsCompleteAndRendersRequiredAndOptional()
    {
        var entry = new BusinessRuleDetailEntry();
        BusinessRuleXamlDecompiler.Decompile(S03SetFieldRequiredLevelXaml, entry, null);

        Assert.AreEqual("complete", entry.XamlParseStatus);
        Assert.IsNull(entry.ParseIssues);

        var actions = entry.Steps.Single().Branches.Single().Steps;
        Assert.AreEqual(6, actions.Count);
        Assert.AreEqual("SetFieldRequiredLevel", actions[4].StepType);
        Assert.AreEqual("mspp_rewriteurl", Arg(actions[4], "ControlId"));
        Assert.AreEqual("Required", Arg(actions[4], "RequiredLevel"));
        Assert.AreEqual("SetFieldRequiredLevel", actions[5].StepType);
        Assert.AreEqual("mspp_webtemplateid", Arg(actions[5], "ControlId"));
        Assert.AreEqual("None", Arg(actions[5], "RequiredLevel"));

        var text = BusinessRuleTextRenderer.Render(entry.Steps);
        var expected = """
            IF mspp_pagetemplate.mspp_type IS NULL
              SET mspp_pagetemplate.mspp_type TO "756150000"
              SHOW mspp_rewriteurl
              HIDE mspp_webtemplateid
              HIDE mspp_usewebsiteheaderandfooter
              SET REQUIRED mspp_rewriteurl
              SET OPTIONAL mspp_webtemplateid
            """;
        Assert.AreEqual(expected.ReplaceLineEndings(), text?.ReplaceLineEndings());
    }

    [TestMethod]
    public void Decompile_DkbrA03_SetFieldRequiredLevel_ParsesIfAndElseBranchesComplete()
    {
        var entry = new BusinessRuleDetailEntry();
        BusinessRuleXamlDecompiler.Decompile(DkbrA03BusinessRequiredXaml, entry, null);

        Assert.AreEqual("complete", entry.XamlParseStatus);
        Assert.IsNull(entry.ParseIssues);

        var branches = entry.Steps.Single().Branches!;
        Assert.AreEqual(2, branches.Count);
        Assert.AreEqual("If", branches[0].BranchType);
        Assert.AreEqual("SetFieldRequiredLevel", branches[0].Steps.Single().StepType);
        Assert.AreEqual("v4_datetime", Arg(branches[0].Steps.Single(), "ControlId"));
        Assert.AreEqual("Required", Arg(branches[0].Steps.Single(), "RequiredLevel"));
        Assert.AreEqual("Else", branches[1].BranchType);
        Assert.IsTrue(branches[1].IsDefault);
        Assert.AreEqual("SetFieldRequiredLevel", branches[1].Steps.Single().StepType);
        Assert.AreEqual("v4_datetime", Arg(branches[1].Steps.Single(), "ControlId"));
        Assert.AreEqual("None", Arg(branches[1].Steps.Single(), "RequiredLevel"));

        var text = BusinessRuleTextRenderer.Render(entry.Steps);
        var expected = """
            IF account.v4_optionset = "100000001"
              SET REQUIRED v4_datetime
            ELSE
              SET OPTIONAL v4_datetime
            """;
        Assert.AreEqual(expected.ReplaceLineEndings(), text?.ReplaceLineEndings());
    }

    [TestMethod]
    public void Render_SetFieldRequiredLevel_Recommended_RendersSetRecommended()
    {
        var steps = new List<WorkflowStepNode>
        {
            new()
            {
                StepType = "SetFieldRequiredLevel",
                Arguments = new List<WorkflowArgument>
                {
                    new() { Name = "ControlId", Direction = "In", Expression = "v4_datetime" },
                    new() { Name = "RequiredLevel", Direction = "In", Expression = "Recommended" }
                }
            }
        };

        Assert.AreEqual("SET RECOMMENDED v4_datetime", BusinessRuleTextRenderer.Render(steps));
    }

    [TestMethod]
    public void Decompile_DkbrA04_ShowError_ParsesSetMessageWithStepLabelComplete()
    {
        var entry = new BusinessRuleDetailEntry();
        BusinessRuleXamlDecompiler.Decompile(DkbrA04ShowErrorXaml, entry, null);

        Assert.AreEqual("complete", entry.XamlParseStatus);
        Assert.IsNull(entry.ParseIssues);

        var action = entry.Steps.Single().Branches.Single().Steps.Single();
        Assert.AreEqual("ShowError", action.StepType);
        Assert.AreEqual("SetMessage", action.SourceActivityType);
        Assert.AreEqual("v4_integer", Arg(action, "ControlId"));
        Assert.AreEqual("Giá trị \"Integer\" phải ≤ 100 & <hợp lệ>", Arg(action, "Message"));

        var text = BusinessRuleTextRenderer.Render(entry.Steps);
        var expected = """
            IF account.v4_integer > 100
              SHOW ERROR ON v4_integer "Giá trị "Integer" phải ≤ 100 & <hợp lệ>"
            """;
        Assert.AreEqual(expected.ReplaceLineEndings(), text?.ReplaceLineEndings());
    }

    [TestMethod]
    public void Decompile_DkbrA10_Recommendation_KeepsApplyActionsNestedInsideRecommendation()
    {
        var entry = new BusinessRuleDetailEntry();
        BusinessRuleXamlDecompiler.Decompile(DkbrA10RecommendationXaml, entry, null);

        Assert.AreEqual("complete", entry.XamlParseStatus);
        Assert.IsNull(entry.ParseIssues);

        var branch = entry.Steps.Single().Branches.Single();
        Assert.AreEqual(1, branch.Steps.Count, "Apply actions must stay nested inside ShowRecommendation, not directly under IF.");

        var rec = branch.Steps.Single();
        Assert.AreEqual("ShowRecommendation", rec.StepType);
        Assert.AreEqual("SetMessage", rec.SourceActivityType);
        Assert.AreEqual("v4_memo", Arg(rec, "ControlId"));
        Assert.AreEqual("Thêm ghi chú", Arg(rec, "Title"));
        Assert.AreEqual("Account Category A nên có ghi chú", Arg(rec, "Details"));

        Assert.IsNotNull(rec.Steps);
        Assert.AreEqual(2, rec.Steps.Count);
        Assert.AreEqual("SetAttributeValue", rec.Steps[0].StepType);
        Assert.AreEqual("v4_memo", rec.Steps[0].Assignments.Single().Field);
        Assert.AreEqual("\"VIP account\"", rec.Steps[0].Assignments.Single().Value);
        Assert.AreEqual("SetAttributeValue", rec.Steps[1].StepType);
        Assert.AreEqual("v4_boolean", rec.Steps[1].Assignments.Single().Field);
        Assert.AreEqual("\"1\"", rec.Steps[1].Assignments.Single().Value);

        var text = BusinessRuleTextRenderer.Render(entry.Steps);
        var expected = """
            IF account.v4_optionset = "100000000" AND account.v4_memo IS NULL
              SHOW RECOMMENDATION ON v4_memo "Thêm ghi chú": "Account Category A nên có ghi chú"
                APPLY:
                  SET account.v4_memo TO "VIP account"
                  SET account.v4_boolean TO "1"
            """;
        Assert.AreEqual(expected.ReplaceLineEndings(), text?.ReplaceLineEndings());
    }

    [TestMethod]
    public void Decompile_DkbrA07_Formula_ParsesAddMultiplyDivideAndTimeSpanComplete()
    {
        var entry = new BusinessRuleDetailEntry();
        BusinessRuleXamlDecompiler.Decompile(DkbrA07FormulaXaml, entry, null);

        Assert.AreEqual("complete", entry.XamlParseStatus);
        Assert.IsNull(entry.ParseIssues);

        var actions = entry.Steps.Single().Branches.Single().Steps;
        Assert.AreEqual(4, actions.Count);

        var dateAdd = actions[0].Assignments.Single().ValueExpressionAst!;
        Assert.AreEqual("function", dateAdd.Kind);
        Assert.AreEqual("Add", dateAdd.Operator);
        Assert.AreEqual("SelectFirstNonNull", dateAdd.Arguments[0].Operator);
        Assert.AreEqual("SelectFirstNonNull", dateAdd.Arguments[1].Operator);
        Assert.AreEqual("XrmTimeSpan", dateAdd.Arguments[1].Arguments[0].Operator);

        var numAdd = actions[1].Assignments.Single().ValueExpressionAst!;
        Assert.AreEqual("function", numAdd.Kind);
        Assert.AreEqual("Add", numAdd.Operator);

        var multiply = actions[2].Assignments.Single().ValueExpressionAst!;
        Assert.AreEqual("function", multiply.Kind);
        Assert.AreEqual("Multiply", multiply.Operator);

        var divide = actions[3].Assignments.Single().ValueExpressionAst!;
        Assert.AreEqual("function", divide.Kind);
        Assert.AreEqual("Divide", divide.Operator);

        var text = BusinessRuleTextRenderer.Render(entry.Steps)!;
        StringAssert.Contains(text, "SET account.lastusedincampaign TO ADD FIRST NON-NULL VALUE OF account.v4_dateonly, FIRST NON-NULL VALUE OF XRM TIME SPAN (years=0, months=0, days=7, hours=0, minutes=0)");
        StringAssert.Contains(text, "SET account.v4_integer TO ADD FIRST NON-NULL VALUE OF account.numberofemployees, FIRST NON-NULL VALUE OF 10");
        StringAssert.Contains(text, "SET account.v4_money TO MULTIPLY FIRST NON-NULL VALUE OF account.creditlimit, FIRST NON-NULL VALUE OF \"2\"");
        StringAssert.Contains(text, "SET account.v4_double TO DIVIDE FIRST NON-NULL VALUE OF account.v4_decimal, FIRST NON-NULL VALUE OF \"4\"");
    }

    [TestMethod]
    public void Decompile_DkbrA08_ClearValue_ResolvesUnassignedObjectVariableToNullLiteral()
    {
        var entry = new BusinessRuleDetailEntry();
        BusinessRuleXamlDecompiler.Decompile(DkbrA08ClearValueXaml, entry, null);

        Assert.AreEqual("complete", entry.XamlParseStatus);
        Assert.IsNull(entry.ParseIssues);

        var actions = entry.Steps.Single().Branches.Single().Steps;
        Assert.AreEqual(3, actions.Count);
        foreach (var action in actions)
        {
            var assignment = action.Assignments.Single();
            Assert.AreEqual("null", assignment.Value);
            Assert.AreEqual("literal", assignment.ValueExpressionAst!.Kind);
            Assert.AreEqual("null", assignment.ValueExpressionAst.DataType);
            Assert.AreEqual("null", assignment.ValueExpressionAst.Value);
        }

        var text = BusinessRuleTextRenderer.Render(entry.Steps);
        var expected = """
            IF account.v4_boolean = "0"
              CLEAR account.v4_memo
              CLEAR account.v4_lookup
              CLEAR account.v4_datetime
            """;
        Assert.AreEqual(expected.ReplaceLineEndings(), text?.ReplaceLineEndings());
        Assert.IsFalse(text!.Contains("OUTPUT OF"));
    }

    [TestMethod]
    public void Decompile_DkbrB01_TextOperators_ParsesNegatedTextOperatorsWithoutRawFallback()
    {
        var entry = new BusinessRuleDetailEntry();
        BusinessRuleXamlDecompiler.Decompile(DkbrB01TextOperatorsXaml, entry, null);

        Assert.AreEqual("complete", entry.XamlParseStatus);
        Assert.IsNull(entry.ParseIssues);

        var branch = entry.Steps.Single().Branches.Single();
        var astNodes = FlattenAst(branch.ConditionExpressionAst!).ToList();
        Assert.IsFalse(astNodes.Any(n => n.Kind == "raw"), "No condition node should fall back to kind='raw'.");

        var comparisonOps = astNodes.Where(n => n.Kind == "comparison").Select(n => n.Operator).ToList();
        CollectionAssert.Contains(comparisonOps, "doesNotContain");
        CollectionAssert.Contains(comparisonOps, "doesNotBeginWith");
        CollectionAssert.Contains(comparisonOps, "doesNotEndWith");
        CollectionAssert.Contains(comparisonOps, "contains");
        CollectionAssert.Contains(comparisonOps, "beginsWith");
        CollectionAssert.Contains(comparisonOps, "endsWith");

        var text = BusinessRuleTextRenderer.Render(entry.Steps)!;
        StringAssert.Contains(text, "account.v4_string DOES NOT CONTAIN \"D\"");
        StringAssert.Contains(text, "account.v4_string DOES NOT BEGIN WITH \"F\"");
        StringAssert.Contains(text, "account.v4_string DOES NOT END WITH \"H\"");
        StringAssert.Contains(text, "LOCK v4_string");
    }

    private static string Arg(WorkflowStepNode step, string name) =>
        step.Arguments!.Single(a => a.Name == name).Expression!;

    private static IEnumerable<WorkflowExpressionNode> FlattenAst(WorkflowExpressionNode node)
    {
        yield return node;
        if (node.Arguments == null) yield break;
        foreach (var child in node.Arguments)
            foreach (var nested in FlattenAst(child))
                yield return nested;
    }
}
