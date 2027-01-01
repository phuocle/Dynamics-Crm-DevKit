#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Wave2Phase2UxAndOpsTests
{
    private sealed class SingleEnvResolver(ConnectionBundle bundle) : IMcpConnectionResolver
    {
        public string StartupEnvId => bundle.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string env, CancellationToken cancellationToken) => Task.FromResult(bundle);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [new ConnectionGroupInfo { Env = bundle.EnvId, Alias = bundle.EnvAlias, IsStartupDefault = true, Connected = true }];
        public IDisposable BeginInvocation() => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }

    private static ConnectionBundle Bundle(FakeSdkClient fake, bool dryRun = false) =>
        new("DEV", fake.Client, dryRun: dryRun, impersonating: null,
            fake.Client, fake.Client, null!, null!, new MetadataService(fake.Client), dispose: null)
        {
            EnvAlias = "DEV"
        };

    private static JsonElement Payload(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, $"Expected success but got error: {Text(result)}");
        Assert.IsNotNull(result.StructuredContent);
        return result.StructuredContent!.Value;
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static void SetPrivateProperty(object target, string propertyName, object value)
    {
        var prop = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        prop!.SetValue(target, value);
    }

    // ── WU2-05: MCP Prompts & Progress ───────────────────────────────────────

    [TestMethod]
    public void WU2_05_PromptCatalog_ExposesStandardPlaybooks()
    {
        var prompts = McpServerHost.GetPromptCatalog();
        Assert.AreEqual(9, prompts.Count);
        var names = prompts.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        CollectionAssert.AreEquivalent(
            new[] { "debug_plugin_error", "dynamic_ribbon_flyout", "entity_erd", "impact_analysis", "pre_release_audit", "scaffold_mda_module", "scaffold_dialog", "security_troubleshoot", "solution_rea" },
            names.ToArray());

        StringAssert.Contains(DevKitPrompts.ImpactAnalysis("account", "cr_price"), "resource='impact'");
        var debugPrompt = DevKitPrompts.DebugPluginError("11111111-1111-1111-1111-111111111111");
        StringAssert.Contains(debugPrompt, "plugin_traces");
        StringAssert.Contains(debugPrompt, "get_context(action='parse_url', input=...)");
        Assert.IsFalse(debugPrompt.Contains("url=..."), "DebugPluginError must use input=..., not url=...");
        StringAssert.Contains(DevKitPrompts.PreReleaseAudit("CoreSol", "UAT"), "health_check");
        var secPrompt = DevKitPrompts.SecurityTroubleshoot("alice@contoso.com", "https://org/main.aspx");
        StringAssert.Contains(secPrompt, "effective_privileges");
        StringAssert.Contains(secPrompt, "get_context(action='parse_url', input=...)");
        Assert.IsFalse(secPrompt.Contains("url=..."), "SecurityTroubleshoot must use input=..., not url=...");
        StringAssert.Contains(DevKitPrompts.EntityErd("account,contact"), "erDiagram");
        StringAssert.Contains(DevKitPrompts.ScaffoldMdaModule("Tickets", "CoreSol"), "CoreSol");
        var dynPrompt = DevKitPrompts.DynamicRibbonFlyout("applicationribbon", "abiz_/lib/shared.js", "abiz_union_hub");
        StringAssert.Contains(dynPrompt, "add_flyout_dynamic");
        StringAssert.Contains(dynPrompt, "dynamic_flyout");
        StringAssert.Contains(dynPrompt, "abiz_union_hub");
    }

    [TestMethod]
    public void CP2_HintsAndGuides_UseCanonicalRouterPayloadAndParameters()
    {
        var notPubField = typeof(DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageAppTool)
            .GetField("NotPublishedNextStep", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var notPubHint = (string)notPubField.GetValue(null)!;
        StringAssert.Contains(notPubHint, "payload={\"appmodules\":\"<AppModuleId>\"}");

        var appGuide = DynamicsCrm.DevKit.Cli.Mcp.Resources.InstructionResources.ManageAppInstructions();
        StringAssert.Contains(appGuide, "\"payload\":{\"backup_path\":\".devkit/{envId}/app/sales_app/...app.json\"}");

        var dataGuide = DynamicsCrm.DevKit.Cli.Mcp.Resources.InstructionResources.DataOperationsGuide();
        StringAssert.Contains(dataGuide, "query_data(mode='search_status')");
        Assert.IsFalse(dataGuide.Contains("use action='status' to check"));
    }

    [TestMethod]
    public async Task WU2_05_ProgressHelper_NoOpsSafelyWhenServerOrTokenMissing()
    {
        await McpProgressHelper.ReportAsync(null, null, 1, 5, "step 1");
        await McpProgressHelper.ReportAsync(null, new ProgressToken("tok-1"), 2, 5, "step 2");
    }

    // ── WU2-06: Audit Configuration Management ───────────────────────────────

    [TestMethod]
    public async Task WU2_06_AuditStatus_ReadsOrgAndAuditedTables()
    {
        using var fake = new FakeSdkClient();
        var auditedEntity = new EntityMetadata { LogicalName = "account", DisplayName = new Label("Account", 1033), IsAuditEnabled = new BooleanManagedProperty(true) };
        var nonAudited = new EntityMetadata { LogicalName = "contact", DisplayName = new Label("Contact", 1033), IsAuditEnabled = new BooleanManagedProperty(false) };

        fake.OnRetrieveMultiple = q => ((QueryExpression)q).EntityName == "organization"
            ? new EntityCollection(new[] { new Entity("organization", Guid.NewGuid()) { ["isauditenabled"] = true, ["isuseraccessauditenabled"] = false } })
            : new EntityCollection();

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = new ParameterCollection { ["EntityMetadata"] = new[] { auditedEntity, nonAudited } }
            },
            _ => throw new NotSupportedException(req.RequestName)
        };

        var tool = new ManageAdminTool(new SingleEnvResolver(Bundle(fake)));
        var result = await tool.InvokeAsync(resource: "audit", action: "status");
        var root = Payload(result);

        Assert.IsTrue(root.GetProperty("organization").GetProperty("isAuditEnabled").GetBoolean());
        Assert.AreEqual(1, root.GetProperty("auditedTableCount").GetInt32());
        Assert.AreEqual("account", root.GetProperty("auditedTables")[0].GetProperty("logicalName").GetString());
    }

    [TestMethod]
    public async Task WU2_06_AuditSetOrg_DefaultsDryRun_AndRequiresElicitationWhenDisabling()
    {
        using var fake = new FakeSdkClient();
        var orgId = Guid.NewGuid();
        var updatedCount = 0;

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression) // RoleGateHelper.IsSystemAdministrator
                return new EntityCollection(new[] { new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" } });
            if (q is QueryExpression qe && qe.EntityName == "organization")
                return new EntityCollection(new[] { new Entity("organization", orgId) { ["isauditenabled"] = true, ["isuseraccessauditenabled"] = true } });
            return new EntityCollection();
        };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
            _ => throw new NotSupportedException(req.RequestName)
        };
        fake.OnUpdate = _ => updatedCount++;

        var dryConn = Bundle(fake, dryRun: true);
        var conn = Bundle(fake);

        // 1. Server-level dry-run -> preview only
        var preview = await AuditConfigurationOperations.RunAsync(
            dryConn, "set_org", null, null,
            McpPayload.From(JsonNode.Parse("""{"is_audit_enabled":false}""")!.AsObject()),
            askUser: null, CancellationToken.None);
        var previewRoot = Payload(preview);
        Assert.AreEqual("not_executed", previewRoot.GetProperty("status").GetString());
        Assert.IsTrue(previewRoot.GetProperty("requiresConfirmation").GetBoolean());
        Assert.AreEqual(0, updatedCount);

        // 2. Live + disabling + no Elicitation -> blocked (non-error [Blocked] guard)
        var blocked = await AuditConfigurationOperations.RunAsync(
            conn, "set_org", null, null,
            McpPayload.From(JsonNode.Parse("""{"is_audit_enabled":false}""")!.AsObject()),
            askUser: null, CancellationToken.None);
        Assert.IsFalse(blocked.IsError == true);
        var blockedRoot = Payload(blocked);
        Assert.AreEqual("confirmation_unavailable", blockedRoot.GetProperty("status").GetString());
        Assert.IsFalse(blockedRoot.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, updatedCount);

        // 3. Live + disabling + Accepted Elicitation -> succeeds
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> accept = (req, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                ["confirm_disable_org_audit"] = JsonDocument.Parse("true").RootElement
            }
        });
        var accepted = await AuditConfigurationOperations.RunAsync(
            conn, "set_org", null, null,
            McpPayload.From(JsonNode.Parse("""{"is_audit_enabled":false}""")!.AsObject()),
            askUser: accept, CancellationToken.None);
        var accRoot = Payload(accepted);
        Assert.AreEqual("updated", accRoot.GetProperty("status").GetString());
        Assert.AreEqual(1, updatedCount);
    }

    // ── WU2-07: Validated State/Status Transition (set_state) ────────────────

    [TestMethod]
    public async Task WU2_07_SetState_EnforcesTransitionData_AndResolvesLabels()
    {
        using var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();

        var activeState = new StateOptionMetadata { Value = 0, Label = new Label("Active", 1033), DefaultStatus = 1 };
        var inactiveState = new StateOptionMetadata { Value = 1, Label = new Label("Inactive", 1033), DefaultStatus = 2 };

        var statusOpen = new StatusOptionMetadata
        {
            Value = 1,
            State = 0,
            Label = new Label("In Progress", 1033),
            TransitionData = "<allowedtransitions xmlns=\"http://schemas.microsoft.com/crm/2009/WebServices\"><allowedtransition sourcestatusid=\"1\" tostatusid=\"2\" /></allowedtransitions>"
        };
        var statusClosed = new StatusOptionMetadata { Value = 2, State = 1, Label = new Label("Completed", 1033) };
        var statusCancelled = new StatusOptionMetadata { Value = 3, State = 1, Label = new Label("Cancelled", 1033) };

        var stateAttr = new StateAttributeMetadata { LogicalName = "statecode", OptionSet = new OptionSetMetadata(new OptionMetadataCollection { activeState, inactiveState }) };
        var statusAttr = new StatusAttributeMetadata { LogicalName = "statuscode", OptionSet = new OptionSetMetadata(new OptionMetadataCollection { statusOpen, statusClosed, statusCancelled }) };

        var meta = new EntityMetadata
        {
            LogicalName = "cr_ticket",
            SchemaName = "cr_ticket",
            DisplayName = new Label("Ticket", 1033)
        };
        SetPrivateProperty(meta, nameof(EntityMetadata.EnforceStateTransitions), true);
        SetPrivateProperty(meta, nameof(EntityMetadata.Attributes), new AttributeMetadata[] { stateAttr, statusAttr });

        Entity? updatedEntity = null;
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = new ParameterCollection { ["EntityMetadata"] = new[] { meta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = meta } },
            _ => throw new NotSupportedException(req.RequestName)
        };
        fake.OnRetrieve = (_, id, _) => new Entity("cr_ticket", id)
        {
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(1)
        };
        fake.OnUpdate = e => updatedEntity = e;

        var tool = new ManageDataTool(new SingleEnvResolver(Bundle(fake)));

        // 1. Disallowed transition (1 -> 3 Cancelled) blocked with allowedTransitions hint
        var blocked = await tool.InvokeAsync(
            resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"state":"Inactive","status":"Cancelled"}""")!.AsObject());
        Assert.IsTrue(blocked.IsError == true);
        StringAssert.Contains(Text(blocked), "EnforceStateTransitions");
        StringAssert.Contains(Text(blocked), "Completed");
        Assert.IsNull(updatedEntity);

        // 2. Allowed transition (1 -> 2 Completed by label, omitting state -> inferred from status!)
        var ok = await tool.InvokeAsync(
            resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"status":"Completed"}""")!.AsObject());
        var root = Payload(ok);
        Assert.AreEqual("updated", root.GetProperty("status").GetString());
        Assert.IsNotNull(updatedEntity);
        Assert.AreEqual(1, updatedEntity!.GetAttributeValue<OptionSetValue>("statecode").Value);
        Assert.AreEqual(2, updatedEntity.GetAttributeValue<OptionSetValue>("statuscode").Value);
    }

    [TestMethod]
    public async Task WU2_07_SetState_RejectsMissingInputsAndInvalidOptions()
    {
        using var fake = new FakeSdkClient();
        var tool = new ManageDataTool(new SingleEnvResolver(Bundle(fake)));

        var missingEntity = await tool.InvokeAsync(resource: "record", action: "set_state", record_id: Guid.NewGuid().ToString("D"),
            payload: JsonNode.Parse("""{"state":1}""")!.AsObject());
        Assert.IsTrue(missingEntity.IsError == true);
        StringAssert.Contains(Text(missingEntity), "entity_name is required");

        var missingId = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "account", record_id: "not-a-guid",
            payload: JsonNode.Parse("""{"state":1}""")!.AsObject());
        Assert.IsTrue(missingId.IsError == true);
        StringAssert.Contains(Text(missingId), "record_id must be a non-empty GUID");

        var missingStateAndStatus = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "account", record_id: Guid.NewGuid().ToString("D"),
            payload: new JsonObject());
        Assert.IsTrue(missingStateAndStatus.IsError == true);
        StringAssert.Contains(Text(missingStateAndStatus), "Provide payload.state and/or payload.status");
    }

    [TestMethod]
    public async Task WU2_07_SetState_ResolvesDefaultStatusAndNoChange()
    {
        using var fake = CreateStateTransitionFake(out var recordId);
        var tool = new ManageDataTool(new SingleEnvResolver(Bundle(fake)));

        var noChange = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"state":"Active"}""")!.AsObject());
        Assert.AreEqual("no_changes", Payload(noChange).GetProperty("status").GetString());

        var change = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"state":"Inactive"}""")!.AsObject());
        Assert.AreEqual("updated", Payload(change).GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task WU2_07_SetState_RejectsUnknownStateAndStatus()
    {
        using var fake = CreateStateTransitionFake(out var recordId);
        var tool = new ManageDataTool(new SingleEnvResolver(Bundle(fake)));

        var invalidState = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"state":"Paused"}""")!.AsObject());
        Assert.IsTrue(invalidState.IsError == true);
        StringAssert.Contains(Text(invalidState), "State 'Paused' is not valid");

        var invalidStatus = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"state":"Active","status":"Missing"}""")!.AsObject());
        Assert.IsTrue(invalidStatus.IsError == true);
        StringAssert.Contains(Text(invalidStatus), "Status 'Missing' is not valid for state 'Active'");
    }

    [TestMethod]
    public async Task WU2_07_SetState_RejectsMissingEntityGuidAndStatePayload()
    {
        using var fake = CreateStateTransitionFake(out var recordId);
        var tool = new ManageDataTool(new SingleEnvResolver(Bundle(fake)));

        var missingEntity = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: " ", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"state":1}""")!.AsObject());
        Assert.IsTrue(missingEntity.IsError == true);
        StringAssert.Contains(Text(missingEntity), "entity_name is required");

        var invalidId = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: Guid.Empty.ToString("D"),
            payload: JsonNode.Parse("""{"state":1}""")!.AsObject());
        Assert.IsTrue(invalidId.IsError == true);
        StringAssert.Contains(Text(invalidId), "record_id must be a non-empty GUID");

        var missingState = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: new JsonObject());
        Assert.IsTrue(missingState.IsError == true);
        StringAssert.Contains(Text(missingState), "Provide payload.state and/or payload.status");
    }

    [TestMethod]
    public async Task WU2_07_SetState_DryRunResolvesLabelsAndDoesNotUpdate()
    {
        using var fake = CreateStateTransitionFake(out var recordId);
        var updated = false;
        fake.OnUpdate = _ => updated = true;
        var tool = new ManageDataTool(new SingleEnvResolver(Bundle(fake, dryRun: true)));

        var result = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"state":"Inactive"}""")!.AsObject());

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "Active/Open");
        StringAssert.Contains(Text(result), "Inactive/Closed");
        Assert.IsFalse(updated, "dry-run state transitions must not mutate the record");
    }

    [TestMethod]
    public async Task WU2_07_SetState_ReturnsNoChangesAndInfersStateFromStatus()
    {
        using var fake = CreateStateTransitionFake(out var recordId);
        var tool = new ManageDataTool(new SingleEnvResolver(Bundle(fake, dryRun: true)));

        var unchanged = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"state":0,"status":1}""")!.AsObject());
        Assert.IsFalse(unchanged.IsError == true, Text(unchanged));
        StringAssert.Contains(Text(unchanged), "No changes required");

        var inferred = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
            payload: JsonNode.Parse("""{"status":"Closed"}""")!.AsObject());
        Assert.IsFalse(inferred.IsError == true, Text(inferred));
        StringAssert.Contains(Text(inferred), "Active/Open");
        StringAssert.Contains(Text(inferred), "Inactive/Closed");
    }

    [TestMethod]
    public async Task WU2_07_SetState_RejectsStatusForDifferentStateAndEnforcedTransition()
    {
        using (var fake = CreateStateTransitionFake(out var recordId))
        {
            var tool = new ManageDataTool(new SingleEnvResolver(Bundle(fake, dryRun: true)));
            var mismatched = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
                payload: JsonNode.Parse("""{"state":"Active","status":"Closed"}""")!.AsObject());
            Assert.IsTrue(mismatched.IsError == true);
            StringAssert.Contains(Text(mismatched), "belongs to state 'Inactive'");
        }

        using (var fake = CreateStateTransitionFake(out var recordId, enforceTransitions: true))
        {
            var tool = new ManageDataTool(new SingleEnvResolver(Bundle(fake, dryRun: true)));
            var blocked = await tool.InvokeAsync(resource: "record", action: "set_state", entity_name: "cr_ticket", record_id: recordId.ToString("D"),
                payload: JsonNode.Parse("""{"state":"Inactive"}""")!.AsObject());
            Assert.IsTrue(blocked.IsError == true);
            StringAssert.Contains(Text(blocked), "EnforceStateTransitions is enabled");
            StringAssert.Contains(Text(blocked), "Allowed transitions from current status");
        }
    }

    [TestMethod]
    public void WU2_07_SetState_ParsesTransitionDataSafely()
    {
        CollectionAssert.AreEqual(new[] { 2, 3 }, RecordStateTransition.ParseAllowedTransitions(
            "<transitions><allowedtransition tostatusid='2'/><allowedtransition tostatusid='2'/><allowedtransition tostatusid='3'/><allowedtransition tostatusid='bad'/></transitions>"));
        Assert.AreEqual(0, RecordStateTransition.ParseAllowedTransitions("<transitions").Count);
        Assert.AreEqual(0, RecordStateTransition.ParseAllowedTransitions(" ").Count);
    }

    private static FakeSdkClient CreateStateTransitionFake(out Guid recordId, bool enforceTransitions = false)
    {
        var fake = new FakeSdkClient();
        recordId = Guid.NewGuid();
        var activeState = new StateOptionMetadata { Value = 0, Label = new Label("Active", 1033), DefaultStatus = 1 };
        var inactiveState = new StateOptionMetadata { Value = 1, Label = new Label("Inactive", 1033), DefaultStatus = 2 };
        var activeStatus = new StatusOptionMetadata { Value = 1, State = 0, Label = new Label("Open", 1033) };
        var inactiveStatus = new StatusOptionMetadata { Value = 2, State = 1, Label = new Label("Closed", 1033) };
        var metadata = new EntityMetadata
        {
            LogicalName = "cr_ticket",
            SchemaName = "cr_ticket",
            DisplayName = new Label("Ticket", 1033)
        };
        SetPrivateProperty(metadata, nameof(EntityMetadata.EnforceStateTransitions), enforceTransitions);
        if (enforceTransitions)
            activeStatus.TransitionData = "<transitions><allowedtransition tostatusid='1'/></transitions>";
        SetPrivateProperty(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            new StateAttributeMetadata { LogicalName = "statecode", OptionSet = new OptionSetMetadata(new OptionMetadataCollection { activeState, inactiveState }) },
            new StatusAttributeMetadata { LogicalName = "statuscode", OptionSet = new OptionSetMetadata(new OptionMetadataCollection { activeStatus, inactiveStatus }) }
        });
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = new ParameterCollection { ["EntityMetadata"] = new[] { metadata } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } },
            _ => throw new NotSupportedException(req.RequestName)
        };
        fake.OnRetrieve = (_, id, _) => new Entity("cr_ticket", id)
        {
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(1)
        };
        fake.OnUpdate = _ => { };
        return fake;
    }
}
