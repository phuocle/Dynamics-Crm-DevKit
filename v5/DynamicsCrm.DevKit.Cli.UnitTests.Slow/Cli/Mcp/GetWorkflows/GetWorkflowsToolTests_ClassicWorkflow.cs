#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetWorkflows;

[TestClass]
public sealed class GetWorkflowsToolTests_ClassicWorkflow
{
    private const string ValidExportedXaml = """
        <Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                  xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow">
          <mxswa:Workflow>
            <Sequence DisplayName="CreateStep1: Create Follow-up Task">
              <mxswa:SetEntityProperty Attribute="subject" EntityName="task" Value="Follow up" />
              <mxswa:CreateEntity DisplayName="CreateStep1" EntityName="task" Entity="[CreatedEntities(&amp;quot;task&amp;quot;)]" />
            </Sequence>
          </mxswa:Workflow>
        </Activity>
        """;

    private const string UpdatedExportedXaml = """
        <Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                  xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow">
          <mxswa:Workflow>
            <Sequence DisplayName="StopWorkflowStep1: Stop Succeeded" />
          </mxswa:Workflow>
        </Activity>
        """;

    // ─────────────────────────────────────────────────────────────────────────
    // L375.1 — validate
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Validate_ExportedXaml_Valid_ReturnsSuccessWithStepCount()
    {
        using var harness = new WorkflowHarness();
        var result = await harness.RunAsync(
            "validate",
            entityName: "account",
            name: "Account Follow-up",
            payload: new JsonObject { ["xaml"] = ValidExportedXaml, ["mode"] = "background", ["scope"] = "organization", ["ondemand"] = true });

        var data = ExpectSuccess(result);
        Assert.IsTrue(data.GetProperty("valid").GetBoolean());
        Assert.AreEqual("create_from_xaml", data.GetProperty("validationMode").GetString());
        Assert.AreEqual("account", data.GetProperty("entityName").GetString());
        var parseStatus = data.GetProperty("xamlParseStatus").GetString();
        Assert.IsTrue(parseStatus is "complete" or "partial", $"Unexpected xamlParseStatus: '{parseStatus}'");
        Assert.AreEqual(1, data.GetProperty("stepCount").GetInt32());
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Validate_DraftWorkflow_MatchingVersionAndXaml_ReturnsSuccess()
    {
        using var harness = new WorkflowHarness { StateCode = 0, StatusCode = 1, RowVersion = "101" };
        var result = await harness.RunAsync(
            "validate",
            id: harness.WorkflowId.ToString("D"),
            entityName: "account",
            payload: new JsonObject { ["xaml"] = UpdatedExportedXaml, ["expected_version"] = "101" });

        var data = ExpectSuccess(result);
        Assert.IsTrue(data.GetProperty("valid").GetBoolean());
        Assert.AreEqual("update_draft", data.GetProperty("validationMode").GetString());
        Assert.AreEqual("draft", data.GetProperty("state").GetString());
        Assert.AreEqual("101", data.GetProperty("currentVersion").GetString());
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    [DataRow("{\"steps\":[\"create task\"]}", "not JSON or summary DSL")]
    [DataRow("IF account.name == 'Contoso' THEN CREATE task", "not summary DSL")]
    [DataRow("<Activity><unclosed>", "Invalid classic workflow XML")]
    [DataRow("<Workflow xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" />", "root element must be <Activity>")]
    [DataRow("<Activity xmlns=\"urn:custom:fake\"><Workflow /></Activity>", "standard Workflow Foundation namespace")]
    [DataRow("<Activity xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><Sequence /></Activity>", "<mxswa:Workflow>")]
    [DataRow("<Activity xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:mxswa=\"clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow\"><x:Code>void X(){}</x:Code><mxswa:Workflow /></Activity>", "inline <x:Code>")]
    public async Task Validate_RejectsSummaryDslInvalidXmlAndWrongNamespace(string badXaml, string expectedFragment)
    {
        using var harness = new WorkflowHarness();
        var result = await harness.RunAsync(
            "validate",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = badXaml });

        var details = ExpectError(result, "invalid_xaml");
        Assert.IsFalse(details.GetProperty("valid").GetBoolean());
        StringAssert.Contains(result.StructuredContent!.Value.GetProperty("error").GetString(), expectedFragment);
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Validate_ActiveWorkflow_BlocksEdit()
    {
        using var harness = new WorkflowHarness { StateCode = 1, StatusCode = 2 };
        var result = await harness.RunAsync(
            "validate",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["xaml"] = UpdatedExportedXaml });

        ExpectError(result, "blocked_not_draft");
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Validate_VersionMismatch_ReturnsError()
    {
        using var harness = new WorkflowHarness { StateCode = 0, StatusCode = 1, RowVersion = "200" };
        var result = await harness.RunAsync(
            "validate",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["xaml"] = UpdatedExportedXaml, ["expected_version"] = "199" });

        var details = ExpectError(result, "version_mismatch");
        Assert.AreEqual("199", details.GetProperty("expectedVersion").GetString());
        Assert.AreEqual("200", details.GetProperty("actualVersion").GetString());
        Assert.AreEqual(0, harness.TotalWrites);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L375.1 — create (template & exported XAML)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Create_FromTemplate_ExecutesCreateWorkflowFromTemplateAndReadsBackDraft()
    {
        using var harness = new WorkflowHarness { TemplatePrimaryEntity = "account" };
        var result = await harness.RunAsync(
            "create",
            name: "Account Welcome Workflow",
            entityName: "account",
            payload: new JsonObject { ["template_id"] = harness.TemplateId.ToString("D") });

        var data = ExpectSuccess(result);
        Assert.AreEqual("created_draft", data.GetProperty("status").GetString());
        Assert.AreEqual("template", data.GetProperty("source").GetString());
        Assert.AreEqual("draft", data.GetProperty("state").GetString());
        Assert.AreEqual("account", data.GetProperty("entityName").GetString());
        Assert.AreEqual(harness.CreatedWorkflowId, data.GetProperty("id").GetGuid());
        Assert.HasCount(1, harness.TemplateCreateRequests);
        Assert.AreEqual("Account Welcome Workflow", harness.TemplateCreateRequests[0].WorkflowName);
        Assert.AreEqual(harness.TemplateId, harness.TemplateCreateRequests[0].WorkflowTemplateId);
        Assert.HasCount(0, harness.CreatedEntities);
        Assert.IsGreaterThanOrEqualTo(2, harness.RetrieveCount); // template read + readback
    }

    [TestMethod]
    [DataRow(0, 1, "blocked_not_template")]
    [DataRow(5, 3, "blocked_invalid_category")]
    public async Task Create_FromTemplate_RejectsNonTemplateOrWrongCategory(int category, int type, string expectedStatus)
    {
        using var harness = new WorkflowHarness { TemplateCategory = category, TemplateType = type };
        var result = await harness.RunAsync(
            "create",
            name: "Bad Template Workflow",
            payload: new JsonObject { ["template_id"] = harness.TemplateId.ToString("D") });

        ExpectError(result, expectedStatus);
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Create_FromExportedXaml_CreatesDraftAndReadsBackVerified()
    {
        using var harness = new WorkflowHarness();
        var result = await harness.RunAsync(
            "create",
            name: "Account Create Task",
            entityName: "account",
            payload: new JsonObject
            {
                ["xaml"] = ValidExportedXaml,
                ["mode"] = "realtime",
                ["scope"] = "business_unit",
                ["ondemand"] = true,
                ["description"] = "Exported classic workflow"
            });

        var data = ExpectSuccess(result);
        Assert.AreEqual("created_draft", data.GetProperty("status").GetString());
        Assert.AreEqual("exported_xaml", data.GetProperty("source").GetString());
        Assert.AreEqual("draft", data.GetProperty("state").GetString());
        Assert.AreEqual("account", data.GetProperty("entityName").GetString());
        Assert.AreEqual("realtime", data.GetProperty("workflowMode").GetString());
        Assert.AreEqual("business_unit", data.GetProperty("scope").GetString());
        Assert.IsTrue(data.GetProperty("onDemand").GetBoolean());

        Assert.HasCount(1, harness.CreatedEntities);
        var created = harness.CreatedEntities[0];
        Assert.AreEqual("workflow", created.LogicalName);
        Assert.AreEqual(0, created.GetAttributeValue<OptionSetValue>("category").Value);
        Assert.AreEqual(1, created.GetAttributeValue<OptionSetValue>("type").Value);
        Assert.AreEqual(0, created.GetAttributeValue<OptionSetValue>("statecode").Value);
        Assert.AreEqual("account", created.GetAttributeValue<string>("primaryentity"));
        Assert.AreEqual(1, created.GetAttributeValue<OptionSetValue>("mode").Value);
        Assert.AreEqual(2, created.GetAttributeValue<OptionSetValue>("scope").Value);
        Assert.IsTrue(created.GetAttributeValue<bool>("ondemand"));
        Assert.AreEqual(ValidExportedXaml.Trim(), created.GetAttributeValue<string>("xaml"));
        Assert.AreEqual(1, harness.RetrieveCount); // post-create readback
    }

    [TestMethod]
    public async Task Create_DryRun_ZeroWritesForBothTemplateAndXaml()
    {
        using var harness = new WorkflowHarness(dryRun: true);

        var templatePreview = await harness.RunAsync(
            "create",
            name: "DryRun Template",
            payload: new JsonObject { ["template_id"] = harness.TemplateId.ToString("D") });
        var templateData = ExpectDryRun(templatePreview);
        Assert.AreEqual("template", templateData.GetProperty("source").GetString());
        Assert.AreEqual("draft", templateData.GetProperty("state").GetString());

        var xamlPreview = await harness.RunAsync(
            "create",
            name: "DryRun Xaml",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = ValidExportedXaml });
        var xamlData = ExpectDryRun(xamlPreview);
        Assert.AreEqual("exported_xaml", xamlData.GetProperty("source").GetString());
        Assert.AreEqual("account", xamlData.GetProperty("entityName").GetString());

        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Create_RejectsInvalidXamlAndSummaryDsl_ZeroWrites()
    {
        using var harness = new WorkflowHarness();
        var result = await harness.RunAsync(
            "create",
            name: "Bad DSL Workflow",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = "ON CREATE account DO send_email" });

        ExpectError(result, "invalid_xaml");
        Assert.AreEqual(0, harness.TotalWrites);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L375.1 — update (Draft only, concurrency, readback)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Update_DraftWorkflow_UpdatesWithRowVersionConcurrencyAndReadsBack()
    {
        using var harness = new WorkflowHarness { StateCode = 0, StatusCode = 1, RowVersion = "77" };
        var result = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            name: "Renamed Draft Workflow",
            entityName: "account",
            payload: new JsonObject
            {
                ["xaml"] = UpdatedExportedXaml,
                ["expected_version"] = "77",
                ["ondemand"] = true
            });

        var data = ExpectSuccess(result);
        Assert.AreEqual("updated_draft", data.GetProperty("status").GetString());
        Assert.AreEqual("draft", data.GetProperty("state").GetString());
        Assert.AreEqual("77", data.GetProperty("previousVersion").GetString());
        Assert.AreEqual("78", data.GetProperty("version").GetString());
        Assert.AreEqual("Renamed Draft Workflow", data.GetProperty("name").GetString());

        Assert.HasCount(1, harness.UpdateRequests);
        var req = harness.UpdateRequests[0];
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, req.ConcurrencyBehavior);
        Assert.AreEqual("77", req.Target.RowVersion);
        Assert.IsFalse(req.Target.Contains("category"));
        Assert.IsFalse(req.Target.Contains("primaryentity"));
        Assert.IsFalse(req.Target.Contains("statecode"));
        Assert.AreEqual(UpdatedExportedXaml.Trim(), req.Target.GetAttributeValue<string>("xaml"));
        Assert.AreEqual(2, harness.RetrieveCount); // initial load + readback
    }

    [TestMethod]
    public async Task Update_ActiveWorkflow_BlockedWithZeroWrites()
    {
        using var harness = new WorkflowHarness { StateCode = 1, StatusCode = 2 };
        var result = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["xaml"] = UpdatedExportedXaml });

        var details = ExpectError(result, "blocked_not_draft");
        Assert.AreEqual("active", details.GetProperty("currentState").GetString());
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Update_VersionMismatch_BlockedWithZeroWrites()
    {
        using var harness = new WorkflowHarness { StateCode = 0, StatusCode = 1, RowVersion = "88" };
        var result = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["xaml"] = UpdatedExportedXaml, ["expected_version"] = "87" });

        ExpectError(result, "version_mismatch");
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Update_PrimaryEntityMismatch_BlockedWithZeroWrites()
    {
        using var harness = new WorkflowHarness { StateCode = 0, StatusCode = 1, PrimaryEntity = "account" };
        var result = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            entityName: "contact",
            payload: new JsonObject { ["xaml"] = UpdatedExportedXaml });

        ExpectError(result, "blocked_entity_mismatch");
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Update_InvalidXamlOrSummaryDsl_BlockedWithZeroWrites()
    {
        using var harness = new WorkflowHarness { StateCode = 0, StatusCode = 1 };
        var result = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["xaml"] = "{ \"summary\": \"invalid dsl\" }" });

        ExpectError(result, "invalid_xaml");
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Update_ManagedWorkflow_BlockedWithZeroWrites()
    {
        using var harness = new WorkflowHarness { StateCode = 0, StatusCode = 1, IsManaged = true };
        var result = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["xaml"] = UpdatedExportedXaml });

        ExpectError(result, "blocked_managed");
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Update_DryRun_ZeroWrites()
    {
        using var harness = new WorkflowHarness(dryRun: true) { StateCode = 0, StatusCode = 1, RowVersion = "50" };
        var result = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["xaml"] = UpdatedExportedXaml, ["expected_version"] = "50" });

        var data = ExpectDryRun(result);
        Assert.AreEqual("draft", data.GetProperty("state").GetString());
        Assert.AreEqual(0, harness.TotalWrites);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L435.4 — execute_workflow (Active + on-demand + matching table + single execute)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task ExecuteWorkflow_ActiveOnDemandMatchingAccount_ExecutesOnceAndReturnsAcceptedJobId()
    {
        using var harness = new WorkflowHarness
        {
            StateCode = 1,
            StatusCode = 2,
            OnDemand = true,
            PrimaryEntity = "account"
        };

        var result = await harness.RunAsync(
            "execute_workflow",
            id: harness.WorkflowId.ToString("D"),
            entityName: "account",
            payload: new JsonObject { ["record_id"] = harness.AccountRecordId.ToString("D") });

        var data = ExpectSuccess(result);
        Assert.AreEqual("accepted", data.GetProperty("status").GetString());
        Assert.AreEqual("pending_verification", data.GetProperty("executionOutcome").GetString());
        Assert.AreEqual(harness.ExpectedJobId, data.GetProperty("jobId").GetGuid());
        Assert.AreEqual(harness.ExpectedJobId, data.GetProperty("asyncOperationId").GetGuid());
        Assert.AreEqual(harness.WorkflowId, data.GetProperty("workflowId").GetGuid());
        Assert.AreEqual(harness.AccountRecordId, data.GetProperty("recordId").GetGuid());
        Assert.AreEqual("account", data.GetProperty("primaryEntity").GetString());
        StringAssert.Contains(data.GetProperty("hint").GetString(), "system_jobs");

        Assert.HasCount(1, harness.ExecuteWorkflowRequests);
        Assert.AreEqual(harness.WorkflowId, harness.ExecuteWorkflowRequests[0].WorkflowId);
        Assert.AreEqual(harness.AccountRecordId, harness.ExecuteWorkflowRequests[0].EntityId);
    }

    [TestMethod]
    public async Task ExecuteWorkflow_WrongTableEntityName_BlockedWithZeroExecutions()
    {
        using var harness = new WorkflowHarness
        {
            StateCode = 1,
            StatusCode = 2,
            OnDemand = true,
            PrimaryEntity = "account"
        };

        var result = await harness.RunAsync(
            "execute_workflow",
            id: harness.WorkflowId.ToString("D"),
            entityName: "contact",
            payload: new JsonObject { ["record_id"] = harness.AccountRecordId.ToString("D") });

        ExpectError(result, "blocked_entity_mismatch");
        Assert.HasCount(0, harness.ExecuteWorkflowRequests);
    }

    [TestMethod]
    public async Task ExecuteWorkflow_TargetRecordNotFoundOnPrimaryEntity_BlockedWithZeroExecutions()
    {
        using var harness = new WorkflowHarness
        {
            StateCode = 1,
            StatusCode = 2,
            OnDemand = true,
            PrimaryEntity = "account"
        };

        var wrongTableRecordId = Guid.NewGuid();
        var result = await harness.RunAsync(
            "execute_workflow",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["record_id"] = wrongTableRecordId.ToString("D") });

        ExpectError(result, "target_record_not_found");
        Assert.HasCount(0, harness.ExecuteWorkflowRequests);
    }

    [TestMethod]
    public async Task ExecuteWorkflow_DraftWorkflow_BlockedWithZeroExecutions()
    {
        using var harness = new WorkflowHarness
        {
            StateCode = 0,
            StatusCode = 1,
            OnDemand = true,
            PrimaryEntity = "account"
        };

        var result = await harness.RunAsync(
            "execute_workflow",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["record_id"] = harness.AccountRecordId.ToString("D") });

        var details = ExpectError(result, "blocked_not_active");
        Assert.AreEqual("draft", details.GetProperty("currentState").GetString());
        Assert.HasCount(0, harness.ExecuteWorkflowRequests);
    }

    [TestMethod]
    public async Task ExecuteWorkflow_OnDemandFalse_BlockedWithZeroExecutions()
    {
        using var harness = new WorkflowHarness
        {
            StateCode = 1,
            StatusCode = 2,
            OnDemand = false,
            PrimaryEntity = "account"
        };

        var result = await harness.RunAsync(
            "execute_workflow",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["record_id"] = harness.AccountRecordId.ToString("D") });

        ExpectError(result, "blocked_not_ondemand");
        Assert.HasCount(0, harness.ExecuteWorkflowRequests);
    }

    [TestMethod]
    [DataRow(2, "Business Rule")]
    [DataRow(3, "Action")]
    [DataRow(4, "Business Process Flow")]
    [DataRow(5, "Cloud Flow")]
    public async Task ExecuteWorkflow_WrongCategory_BlockedWithZeroExecutions(int category, string expectedCategoryName)
    {
        using var harness = new WorkflowHarness
        {
            Category = category,
            StateCode = 1,
            StatusCode = 2,
            OnDemand = true,
            PrimaryEntity = "account"
        };

        var result = await harness.RunAsync(
            "execute_workflow",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["record_id"] = harness.AccountRecordId.ToString("D") });

        var details = ExpectError(result, "blocked_invalid_category");
        StringAssert.Contains(details.GetProperty("categoryLabel").GetString(), expectedCategoryName);
        Assert.HasCount(0, harness.ExecuteWorkflowRequests);
    }

    [TestMethod]
    public async Task ExecuteWorkflow_DryRun_ZeroExecutions()
    {
        using var harness = new WorkflowHarness(dryRun: true)
        {
            StateCode = 1,
            StatusCode = 2,
            OnDemand = true,
            PrimaryEntity = "account"
        };

        var result = await harness.RunAsync(
            "execute_workflow",
            id: harness.WorkflowId.ToString("D"),
            entityName: "account",
            payload: new JsonObject { ["record_id"] = harness.AccountRecordId.ToString("D") });

        var data = ExpectDryRun(result);
        Assert.AreEqual(harness.WorkflowId, data.GetProperty("workflowId").GetGuid());
        Assert.AreEqual(harness.AccountRecordId, data.GetProperty("recordId").GetGuid());
        Assert.HasCount(0, harness.ExecuteWorkflowRequests);
    }

    [TestMethod]
    public async Task ExecuteWorkflow_SdkFailure_DoesNotRetry()
    {
        using var harness = new WorkflowHarness
        {
            StateCode = 1,
            StatusCode = 2,
            OnDemand = true,
            PrimaryEntity = "account",
            FailExecuteWorkflow = true
        };

        var result = await harness.RunAsync(
            "execute_workflow",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["record_id"] = harness.AccountRecordId.ToString("D") });

        ExpectError(result, "execute_failed");
        Assert.HasCount(1, harness.ExecuteWorkflowRequests);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Workflow Runtime Engine XAML compatibility validation
    // ─────────────────────────────────────────────────────────────────────────

    private static string BuildConditionWorkflowXaml(
        string conditionOperatorTypeArg,
        bool includeContainsElseBranch,
        string? extraBranchProperties = null)
    {
        var elseBranchProp = includeContainsElseBranch
            ? "<x:Boolean x:Key=\"ContainsElseBranch\">False</x:Boolean>"
            : "";
        var branchExtraProps = extraBranchProperties ?? "<x:Null x:Key=\"Else\" />\n<x:Null x:Key=\"Description\" />";
        return $"""
            <Activity x:Class="XrmWorkflow00000000000000000000000000000000"
                      xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                      xmlns:mva="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities"
                      xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk"
                      xmlns:mxsq="clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk"
                      xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow"
                      xmlns:s="clr-namespace:System;assembly=mscorlib"
                      xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <mxswa:Workflow>
                <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionSequence, Microsoft.Crm.Workflow" DisplayName="ConditionStep1">
                  <mxswa:ActivityReference.Arguments>
                    <InArgument x:TypeArguments="x:Boolean" x:Key="Wait">False</InArgument>
                  </mxswa:ActivityReference.Arguments>
                  <mxswa:ActivityReference.Properties>
                    <sco:Collection x:TypeArguments="Variable" x:Key="Variables">
                      <Variable x:TypeArguments="x:Boolean" Default="False" Name="ConditionBranchStep2_condition" />
                      <Variable x:TypeArguments="x:Object" Name="ConditionBranchStep2_1" />
                    </sco:Collection>
                    <sco:Collection x:TypeArguments="Activity" x:Key="Activities">
                      <mxswa:GetEntityProperty Attribute="name" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" Value="[ConditionBranchStep2_1]" />
                      <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow" DisplayName="EvaluateCondition">
                        <mxswa:ActivityReference.Arguments>
                          <InArgument x:TypeArguments="{conditionOperatorTypeArg}" x:Key="ConditionOperator">NotNull</InArgument>
                          <x:Null x:Key="Parameters" />
                          <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep2_1]</InArgument>
                          <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep2_condition]</OutArgument>
                        </mxswa:ActivityReference.Arguments>
                      </mxswa:ActivityReference>
                      <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow" DisplayName="ConditionBranchStep2">
                        <mxswa:ActivityReference.Arguments>
                          <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[ConditionBranchStep2_condition]</InArgument>
                        </mxswa:ActivityReference.Arguments>
                        <mxswa:ActivityReference.Properties>
                          <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow" DisplayName="ConditionBranchStep2">
                            <mxswa:ActivityReference.Properties>
                              <sco:Collection x:TypeArguments="Activity" x:Key="Activities" />
                            </mxswa:ActivityReference.Properties>
                          </mxswa:ActivityReference>
                          {branchExtraProps}
                        </mxswa:ActivityReference.Properties>
                      </mxswa:ActivityReference>
                    </sco:Collection>
                    {elseBranchProp}
                  </mxswa:ActivityReference.Properties>
                </mxswa:ActivityReference>
              </mxswa:Workflow>
            </Activity>
            """;
    }

    [TestMethod]
    public async Task Validate_RejectsEvaluateConditionWithWrongConditionOperatorNamespace()
    {
        using var harness = new WorkflowHarness();
        var badXaml = BuildConditionWorkflowXaml(
            conditionOperatorTypeArg: "mxswa:ConditionOperator",
            includeContainsElseBranch: true);

        var result = await harness.RunAsync(
            "validate",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = badXaml });

        var details = ExpectError(result, "invalid_xaml");
        Assert.IsFalse(details.GetProperty("valid").GetBoolean());
        var issues = details.GetProperty("parseIssues");
        Assert.AreEqual(1, issues.GetArrayLength());
        Assert.AreEqual("INVALID_CONDITION_OPERATOR_NAMESPACE", issues[0].GetProperty("code").GetString());
        StringAssert.Contains(issues[0].GetProperty("message").GetString(), "mxsq:ConditionOperator");
    }

    [TestMethod]
    public async Task Validate_RejectsMissingContainsElseBranch()
    {
        using var harness = new WorkflowHarness();
        var badXaml = BuildConditionWorkflowXaml(
            conditionOperatorTypeArg: "mxsq:ConditionOperator",
            includeContainsElseBranch: false);

        var result = await harness.RunAsync(
            "validate",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = badXaml });

        var details = ExpectError(result, "invalid_xaml");
        Assert.IsFalse(details.GetProperty("valid").GetBoolean());
        var issues = details.GetProperty("parseIssues");
        Assert.AreEqual(1, issues.GetArrayLength());
        Assert.AreEqual("MISSING_CONTAINS_ELSE_BRANCH", issues[0].GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task Create_RejectsInvalidRuntimeXamlBeforeCallingDataverse()
    {
        using var harness = new WorkflowHarness();
        var badXaml = BuildConditionWorkflowXaml(
            conditionOperatorTypeArg: "mxswa:ConditionOperator",
            includeContainsElseBranch: false);

        var result = await harness.RunAsync(
            "create",
            name: "Broken Condition Workflow",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = badXaml });

        var details = ExpectError(result, "invalid_xaml");
        Assert.HasCount(0, harness.CreatedEntities, "Must block create before writing to Dataverse.");
        var codes = details.GetProperty("parseIssues").EnumerateArray().Select(i => i.GetProperty("code").GetString()).ToArray();
        Assert.AreEqual(2, codes.Length);
        CollectionAssert.Contains(codes, "INVALID_CONDITION_OPERATOR_NAMESPACE");
        CollectionAssert.Contains(codes, "MISSING_CONTAINS_ELSE_BRANCH");
    }

    [TestMethod]
    public async Task Validate_Create_AndUpdate_AcceptStandardConditionBranchNullElseAndDescription()
    {
        using var harness = new WorkflowHarness();
        var standardExportedXaml = BuildConditionWorkflowXaml(
            conditionOperatorTypeArg: "mxsq:ConditionOperator",
            includeContainsElseBranch: true,
            extraBranchProperties: "<x:Null x:Key=\"Else\" />\n<x:Null x:Key=\"Description\" />");

        var valRes = await harness.RunAsync(
            "validate",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = standardExportedXaml });
        var valData = ExpectSuccess(valRes);
        Assert.IsTrue(valData.GetProperty("valid").GetBoolean());

        var createRes = await harness.RunAsync(
            "create",
            name: "Valid Condition Workflow",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = standardExportedXaml });
        ExpectSuccess(createRes);
        Assert.HasCount(1, harness.CreatedEntities);

        var updateRes = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject { ["xaml"] = standardExportedXaml });
        ExpectSuccess(updateRes);
        Assert.HasCount(1, harness.UpdateRequests);
    }

    [TestMethod]
    public async Task Validate_AcceptsConditionBranchWithStringDescriptionAndNonNullElse()
    {
        using var harness = new WorkflowHarness();
        var xamlWithStringDescAndElse = BuildConditionWorkflowXaml(
            conditionOperatorTypeArg: "mxsq:ConditionOperator",
            includeContainsElseBranch: true,
            extraBranchProperties: """
                <mxswa:ActivityReference x:Key="Else" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow" DisplayName="ConditionBranchStep2Else">
                  <mxswa:ActivityReference.Properties>
                    <sco:Collection x:TypeArguments="Activity" x:Key="Activities" />
                  </mxswa:ActivityReference.Properties>
                </mxswa:ActivityReference>
                <x:String x:Key="Description">Check account name</x:String>
                """);

        var valRes = await harness.RunAsync(
            "validate",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = xamlWithStringDescAndElse });
        var valData = ExpectSuccess(valRes);
        Assert.IsTrue(valData.GetProperty("valid").GetBoolean());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Phase 1 (Solution REA) — Trigger & execution key parity + GetWorkflows detail
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Create_ExportedXaml_WithAllTriggerAndExecutionKeys_PersistsAndReadsBack()
    {
        using var harness = new WorkflowHarness();
        var result = await harness.RunAsync(
            "create",
            name: "Account Trigger Parity",
            entityName: "account",
            payload: new JsonObject
            {
                ["xaml"] = ValidExportedXaml,
                ["mode"] = "realtime",
                ["scope"] = "business_unit",
                ["ondemand"] = true,
                ["triggeroncreate"] = true,
                ["triggerondelete"] = false,
                ["triggeronupdateattributelist"] = " Name, statecode, name , revenue ",
                ["subprocess"] = true,
                ["runas"] = "calling_user",
                ["asyncautodelete"] = true,
                ["syncworkflowlogonfailure"] = true
            });

        var data = ExpectSuccess(result);
        Assert.HasCount(1, harness.CreatedEntities);
        var created = harness.CreatedEntities[0];
        Assert.IsTrue(created.GetAttributeValue<bool>("triggeroncreate"));
        Assert.IsFalse(created.GetAttributeValue<bool>("triggerondelete"));
        Assert.AreEqual("name,statecode,revenue", created.GetAttributeValue<string>("triggeronupdateattributelist"));
        Assert.IsTrue(created.GetAttributeValue<bool>("subprocess"));
        Assert.AreEqual(1, created.GetAttributeValue<OptionSetValue>("runas")?.Value);
        Assert.IsTrue(created.GetAttributeValue<bool>("asyncautodelete"));
        Assert.IsTrue(created.GetAttributeValue<bool>("syncworkflowlogonfailure"));

        Assert.IsTrue(data.GetProperty("triggerOnCreate").GetBoolean());
        Assert.IsFalse(data.GetProperty("triggerOnDelete").GetBoolean());
        Assert.AreEqual("name,statecode,revenue", data.GetProperty("triggerOnUpdateAttributeList").GetString());
        Assert.IsTrue(data.GetProperty("subprocess").GetBoolean());
        Assert.AreEqual("calling_user", data.GetProperty("runAs").GetString());
        Assert.IsTrue(data.GetProperty("asyncAutoDelete").GetBoolean());
        Assert.IsTrue(data.GetProperty("syncWorkflowLogOnFailure").GetBoolean());
    }

    [TestMethod]
    public async Task Update_DraftWorkflow_WithTriggerKeysAndClearUpdateAttributes_PersistsAndReadsBack()
    {
        using var harness = new WorkflowHarness { StateCode = 0, StatusCode = 1, RowVersion = "20" };
        var result = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject
            {
                ["expected_version"] = "20",
                ["triggeroncreate"] = true,
                ["triggerondelete"] = true,
                ["triggeronupdateattributelist"] = "name,telephone1",
                ["subprocess"] = true,
                ["runas"] = "0",
                ["asyncautodelete"] = false,
                ["syncworkflowlogonfailure"] = true
            });

        var data = ExpectSuccess(result);
        Assert.HasCount(1, harness.UpdateRequests);
        var target = harness.UpdateRequests[0].Target;
        Assert.IsTrue(target.GetAttributeValue<bool>("triggeroncreate"));
        Assert.IsTrue(target.GetAttributeValue<bool>("triggerondelete"));
        Assert.AreEqual("name,telephone1", target.GetAttributeValue<string>("triggeronupdateattributelist"));
        Assert.IsTrue(target.GetAttributeValue<bool>("subprocess"));
        Assert.AreEqual(0, target.GetAttributeValue<OptionSetValue>("runas")?.Value);
        Assert.IsFalse(target.GetAttributeValue<bool>("asyncautodelete"));
        Assert.IsTrue(target.GetAttributeValue<bool>("syncworkflowlogonfailure"));

        Assert.AreEqual("owner", data.GetProperty("runAs").GetString());
        Assert.AreEqual("name,telephone1", data.GetProperty("triggerOnUpdateAttributeList").GetString());
        Assert.IsTrue(data.GetProperty("syncWorkflowLogOnFailure").GetBoolean());

        var clearResult = await harness.RunAsync(
            "update",
            id: harness.WorkflowId.ToString("D"),
            payload: new JsonObject
            {
                ["triggeronupdateattributelist"] = ""
            });
        ExpectSuccess(clearResult);
        Assert.HasCount(2, harness.UpdateRequests);
        Assert.IsTrue(harness.UpdateRequests[1].Target.Contains("triggeronupdateattributelist"));
        Assert.IsNull(harness.UpdateRequests[1].Target["triggeronupdateattributelist"]);
    }

    [TestMethod]
    public async Task Validate_RejectsInvalidRunAsInvalidBoolAndInvalidUpdateAttributeList()
    {
        using var harness = new WorkflowHarness();

        var badRunAs = await harness.RunAsync(
            "validate",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = ValidExportedXaml, ["runas"] = "system_admin" });
        Assert.IsTrue(badRunAs.IsError == true);
        StringAssert.Contains(badRunAs.Content[0].ToString(), "Invalid workflow runas");

        var badBool = await harness.RunAsync(
            "validate",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = ValidExportedXaml, ["triggeroncreate"] = "not_a_bool" });
        Assert.IsTrue(badBool.IsError == true);
        StringAssert.Contains(badBool.Content[0].ToString(), "must be a boolean");

        var badAttr = await harness.RunAsync(
            "validate",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = ValidExportedXaml, ["triggeronupdateattributelist"] = "name,bad field!" });
        Assert.IsTrue(badAttr.IsError == true);
        StringAssert.Contains(badAttr.Content[0].ToString(), "Invalid attribute logical name");
        Assert.AreEqual(0, harness.TotalWrites);
    }

    [TestMethod]
    public async Task Create_ExportedXaml_OmittedTriggerKeys_PreservesBackwardCompatibleDefaults()
    {
        using var harness = new WorkflowHarness();
        var result = await harness.RunAsync(
            "create",
            name: "Minimal Legacy Workflow",
            entityName: "account",
            payload: new JsonObject { ["xaml"] = ValidExportedXaml });

        ExpectSuccess(result);
        var created = harness.CreatedEntities[0];
        Assert.IsFalse(created.GetAttributeValue<bool>("subprocess"));
        Assert.IsFalse(created.Contains("triggeroncreate"));
        Assert.IsFalse(created.Contains("triggerondelete"));
        Assert.IsFalse(created.Contains("triggeronupdateattributelist"));
        Assert.IsFalse(created.Contains("runas"));
        Assert.IsFalse(created.Contains("asyncautodelete"));
        Assert.IsFalse(created.Contains("syncworkflowlogonfailure"));
    }

    [TestMethod]
    public void GetWorkflowsTool_Detail_IncludesSyncWorkflowLogOnFailureAndRunAsFallback()
    {
        var wfId = Guid.NewGuid();
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ =>
        {
            var e = new Entity("workflow", wfId)
            {
                ["name"] = "Detail Trigger Test",
                ["primaryentity"] = "account",
                ["category"] = new OptionSetValue(0),
                ["mode"] = new OptionSetValue(1),
                ["scope"] = new OptionSetValue(4),
                ["runas"] = new OptionSetValue(1),
                ["triggeroncreate"] = true,
                ["triggerondelete"] = false,
                ["triggeronupdateattributelist"] = "name,revenue",
                ["ondemand"] = true,
                ["subprocess"] = true,
                ["asyncautodelete"] = true,
                ["syncworkflowlogonfailure"] = true,
                ["xaml"] = ValidExportedXaml
            };
            return new EntityCollection([e]);
        };

        var tool = new DynamicsCrm.DevKit.Cli.Mcp.Tools.GetWorkflowsTool(fake.Client);
        var result = tool.get_workflows(workflow_id: wfId.ToString("D"));
        var data = ExpectSuccess(result);
        var wf = data.GetProperty("workflows")[0];

        Assert.AreEqual("Calling User", wf.GetProperty("runAs").GetString());
        Assert.IsTrue(wf.GetProperty("triggerOnCreate").GetBoolean());
        Assert.IsFalse(wf.GetProperty("triggerOnDelete").GetBoolean());
        Assert.AreEqual("name,revenue", wf.GetProperty("triggerOnUpdateFields").GetString());
        Assert.IsTrue(wf.GetProperty("subprocess").GetBoolean());
        Assert.IsTrue(wf.GetProperty("asyncAutoDelete").GetBoolean());
        Assert.IsTrue(wf.GetProperty("syncWorkflowLogOnFailure").GetBoolean());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers & test harness
    // ─────────────────────────────────────────────────────────────────────────

    private static JsonElement ExpectSuccess(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        return result.StructuredContent!.Value;
    }

    private static JsonElement ExpectDryRun(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("not_executed", root.GetProperty("status").GetString());
        return root;
    }

    private static JsonElement ExpectError(CallToolResult result, string expectedStatus)
    {
        Assert.IsTrue(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        var details = root.TryGetProperty("details", out var wrapped) ? wrapped : root;
        Assert.AreEqual(expectedStatus, details.GetProperty("status").GetString(), root.GetRawText());
        return details;
    }

    private sealed class WorkflowHarness : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly ConnectionBundle _conn;
        private readonly List<EntityMetadata> _entities =
        [
            TestMetadata.Entity("account", "Account"),
            TestMetadata.Entity("contact", "Contact")
        ];

        internal Guid WorkflowId { get; } = Guid.NewGuid();
        internal Guid TemplateId { get; } = Guid.NewGuid();
        internal Guid CreatedWorkflowId { get; } = Guid.NewGuid();
        internal Guid AccountRecordId { get; } = Guid.NewGuid();
        internal Guid ExpectedJobId { get; } = Guid.NewGuid();

        internal int Category { get; init; }
        internal int Type { get; init; } = 1;
        internal int StateCode { get; init; }
        internal int StatusCode { get; init; } = 1;
        internal bool IsManaged { get; init; }
        internal bool OnDemand { get; init; }
        internal string PrimaryEntity { get; init; } = "account";
        internal string RowVersion { get; init; } = "10";
        internal int TemplateCategory { get; init; }
        internal int TemplateType { get; init; } = 3;
        internal string TemplatePrimaryEntity { get; init; } = "account";
        internal bool FailExecuteWorkflow { get; init; }

        internal int RetrieveCount { get; private set; }
        internal List<Entity> CreatedEntities { get; } = [];
        internal List<CreateWorkflowFromTemplateRequest> TemplateCreateRequests { get; } = [];
        internal List<UpdateRequest> UpdateRequests { get; } = [];
        internal List<ExecuteWorkflowRequest> ExecuteWorkflowRequests { get; } = [];
        internal int TotalWrites => CreatedEntities.Count + TemplateCreateRequests.Count + UpdateRequests.Count + ExecuteWorkflowRequests.Count;

        private string _storedName = "Classic Workflow W1";
        private string _storedXaml = ValidExportedXaml;
        private int _storedMode;
        private int _storedScope = 4;
        private bool? _storedOnDemand;
        private bool? _storedSubprocess;
        private bool? _storedTriggerOnCreate;
        private bool? _storedTriggerOnDelete;
        private string? _storedTriggerOnUpdateAttributeList;
        private int? _storedRunAs;
        private bool? _storedAsyncAutoDelete;
        private bool? _storedSyncWorkflowLogOnFailure;
        private string? _storedEntity;

        internal WorkflowHarness(bool dryRun = false)
        {
            _conn = new ConnectionBundle(
                "sandbox",
                _fake.Client,
                dryRun,
                null,
                _fake.Client,
                _fake.Client,
                null!,
                null!,
                null!);

            _fake.OnRetrieve = (entityName, id, columns) =>
            {
                if (string.Equals(entityName, "workflow", StringComparison.OrdinalIgnoreCase))
                {
                    RetrieveCount++;
                    if (id == TemplateId)
                    {
                        return new Entity("workflow", TemplateId)
                        {
                            ["name"] = "Account Template",
                            ["category"] = new OptionSetValue(TemplateCategory),
                            ["type"] = new OptionSetValue(TemplateType),
                            ["ismanaged"] = false,
                            ["primaryentity"] = TemplatePrimaryEntity,
                            ["statecode"] = new OptionSetValue(0),
                            ["statuscode"] = new OptionSetValue(1)
                        };
                    }

                    if (id == CreatedWorkflowId)
                    {
                        var createdRow = new Entity("workflow", CreatedWorkflowId)
                        {
                            RowVersion = "1",
                            ["name"] = _storedName,
                            ["category"] = new OptionSetValue(0),
                            ["type"] = new OptionSetValue(1),
                            ["ismanaged"] = false,
                            ["primaryentity"] = _storedEntity ?? PrimaryEntity,
                            ["statecode"] = new OptionSetValue(0),
                            ["statuscode"] = new OptionSetValue(1),
                            ["mode"] = new OptionSetValue(_storedMode),
                            ["scope"] = new OptionSetValue(_storedScope),
                            ["ondemand"] = _storedOnDemand ?? false,
                            ["subprocess"] = _storedSubprocess ?? false,
                            ["xaml"] = _storedXaml
                        };
                        if (_storedTriggerOnCreate.HasValue) createdRow["triggeroncreate"] = _storedTriggerOnCreate.Value;
                        if (_storedTriggerOnDelete.HasValue) createdRow["triggerondelete"] = _storedTriggerOnDelete.Value;
                        if (_storedTriggerOnUpdateAttributeList != null) createdRow["triggeronupdateattributelist"] = _storedTriggerOnUpdateAttributeList;
                        if (_storedRunAs.HasValue) createdRow["runas"] = new OptionSetValue(_storedRunAs.Value);
                        if (_storedAsyncAutoDelete.HasValue) createdRow["asyncautodelete"] = _storedAsyncAutoDelete.Value;
                        if (_storedSyncWorkflowLogOnFailure.HasValue) createdRow["syncworkflowlogonfailure"] = _storedSyncWorkflowLogOnFailure.Value;
                        return createdRow;
                    }

                    if (id == WorkflowId)
                    {
                        var version = int.TryParse(RowVersion, out var parsed)
                            ? (parsed + UpdateRequests.Count).ToString()
                            : RowVersion;
                        var existingRow = new Entity("workflow", WorkflowId)
                        {
                            RowVersion = version,
                            ["name"] = _storedName,
                            ["category"] = new OptionSetValue(Category),
                            ["type"] = new OptionSetValue(Type),
                            ["ismanaged"] = IsManaged,
                            ["primaryentity"] = PrimaryEntity,
                            ["statecode"] = new OptionSetValue(StateCode),
                            ["statuscode"] = new OptionSetValue(StatusCode),
                            ["mode"] = new OptionSetValue(_storedMode),
                            ["scope"] = new OptionSetValue(_storedScope),
                            ["ondemand"] = _storedOnDemand ?? OnDemand,
                            ["subprocess"] = _storedSubprocess ?? false,
                            ["xaml"] = _storedXaml
                        };
                        if (_storedTriggerOnCreate.HasValue) existingRow["triggeroncreate"] = _storedTriggerOnCreate.Value;
                        if (_storedTriggerOnDelete.HasValue) existingRow["triggerondelete"] = _storedTriggerOnDelete.Value;
                        if (_storedTriggerOnUpdateAttributeList != null) existingRow["triggeronupdateattributelist"] = _storedTriggerOnUpdateAttributeList;
                        if (_storedRunAs.HasValue) existingRow["runas"] = new OptionSetValue(_storedRunAs.Value);
                        if (_storedAsyncAutoDelete.HasValue) existingRow["asyncautodelete"] = _storedAsyncAutoDelete.Value;
                        if (_storedSyncWorkflowLogOnFailure.HasValue) existingRow["syncworkflowlogonfailure"] = _storedSyncWorkflowLogOnFailure.Value;
                        return existingRow;
                    }

                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { Message = $"workflow With Id = {id:D} Does Not Exist" },
                        new FaultReason("Does Not Exist"));
                }

                if (string.Equals(entityName, "account", StringComparison.OrdinalIgnoreCase) && id == AccountRecordId)
                    return new Entity("account", AccountRecordId);

                throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { Message = $"{entityName} With Id = {id:D} Does Not Exist" },
                    new FaultReason("Does Not Exist"));
            };

            _fake.OnCreate = entity =>
            {
                CreatedEntities.Add(entity);
                _storedName = entity.GetAttributeValue<string>("name") ?? _storedName;
                _storedEntity = entity.GetAttributeValue<string>("primaryentity") ?? PrimaryEntity;
                _storedXaml = entity.GetAttributeValue<string>("xaml") ?? _storedXaml;
                _storedMode = entity.GetAttributeValue<OptionSetValue>("mode")?.Value ?? 0;
                _storedScope = entity.GetAttributeValue<OptionSetValue>("scope")?.Value ?? 4;
                _storedOnDemand = entity.GetAttributeValue<bool?>("ondemand");
                _storedSubprocess = entity.GetAttributeValue<bool?>("subprocess");
                _storedTriggerOnCreate = entity.GetAttributeValue<bool?>("triggeroncreate");
                _storedTriggerOnDelete = entity.GetAttributeValue<bool?>("triggerondelete");
                _storedTriggerOnUpdateAttributeList = entity.GetAttributeValue<string>("triggeronupdateattributelist");
                _storedRunAs = entity.GetAttributeValue<OptionSetValue>("runas")?.Value;
                _storedAsyncAutoDelete = entity.GetAttributeValue<bool?>("asyncautodelete");
                _storedSyncWorkflowLogOnFailure = entity.GetAttributeValue<bool?>("syncworkflowlogonfailure");
                return CreatedWorkflowId;
            };

            _fake.OnExecute = request =>
            {
                if (request is RetrieveAllEntitiesRequest)
                {
                    return new RetrieveAllEntitiesResponse
                    {
                        Results = { ["EntityMetadata"] = _entities.ToArray() }
                    };
                }

                if (request is CreateWorkflowFromTemplateRequest templateReq)
                {
                    TemplateCreateRequests.Add(templateReq);
                    _storedName = templateReq.WorkflowName;
                    _storedEntity = TemplatePrimaryEntity;
                    return new CreateWorkflowFromTemplateResponse
                    {
                        Results = { ["Id"] = CreatedWorkflowId }
                    };
                }

                if (request is UpdateRequest updateReq)
                {
                    UpdateRequests.Add(updateReq);
                    if (updateReq.Target.Contains("name"))
                        _storedName = updateReq.Target.GetAttributeValue<string>("name");
                    if (updateReq.Target.Contains("xaml"))
                        _storedXaml = updateReq.Target.GetAttributeValue<string>("xaml");
                    if (updateReq.Target.Contains("ondemand"))
                        _storedOnDemand = updateReq.Target.GetAttributeValue<bool>("ondemand");
                    if (updateReq.Target.Contains("subprocess"))
                        _storedSubprocess = updateReq.Target.GetAttributeValue<bool>("subprocess");
                    if (updateReq.Target.Contains("triggeroncreate"))
                        _storedTriggerOnCreate = updateReq.Target.GetAttributeValue<bool>("triggeroncreate");
                    if (updateReq.Target.Contains("triggerondelete"))
                        _storedTriggerOnDelete = updateReq.Target.GetAttributeValue<bool>("triggerondelete");
                    if (updateReq.Target.Contains("triggeronupdateattributelist"))
                        _storedTriggerOnUpdateAttributeList = updateReq.Target.GetAttributeValue<string>("triggeronupdateattributelist");
                    if (updateReq.Target.Contains("runas"))
                        _storedRunAs = updateReq.Target.GetAttributeValue<OptionSetValue>("runas")?.Value;
                    if (updateReq.Target.Contains("asyncautodelete"))
                        _storedAsyncAutoDelete = updateReq.Target.GetAttributeValue<bool>("asyncautodelete");
                    if (updateReq.Target.Contains("syncworkflowlogonfailure"))
                        _storedSyncWorkflowLogOnFailure = updateReq.Target.GetAttributeValue<bool>("syncworkflowlogonfailure");
                    return new UpdateResponse();
                }

                if (request is ExecuteWorkflowRequest execReq)
                {
                    ExecuteWorkflowRequests.Add(execReq);
                    if (FailExecuteWorkflow)
                        throw new InvalidOperationException("Simulated Dataverse workflow execution fault.");
                    return new ExecuteWorkflowResponse
                    {
                        Results = { ["Id"] = ExpectedJobId }
                    };
                }

                throw new InvalidOperationException($"Unexpected SDK request: {request.GetType().Name} ({request.RequestName})");
            };
        }

        internal Task<CallToolResult> RunAsync(
            string action,
            string? id = null,
            string? name = null,
            string? entityName = null,
            string? solutionName = null,
            JsonObject? payload = null) =>
            ClassicWorkflowOperations.RunAsync(
                _conn,
                action,
                id,
                name,
                entityName,
                solutionName,
                McpPayload.From(payload),
                CancellationToken.None);

        public void Dispose()
        {
            _conn.Dispose();
            _fake.Dispose();
        }
    }
}
