using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Command;

[TestClass]
[DoNotParallelize]
public sealed class ManageCommandSolutionFakeSdkTests_Step5B
{
    private FakeSdkClient _fake = null!;
    private readonly List<Entity> _appActions = new();
    private readonly List<Entity> _appActionRules = new();
    private readonly List<(Guid CommandId, Guid RuleId)> _ruleLinks = new();
    private readonly List<Entity> _appModules = new();
    private readonly List<Entity> _canvasApps = new();
    private readonly List<Entity> _appModuleComponents = new();
    private readonly List<Entity> _publishers = new();
    private readonly List<Entity> _solutions = new();
    private readonly List<Entity> _componentDefinitions = new();
    private EntityMetadata _accountMeta = null!;
    private Entity _entityRecord = null!;

    private readonly List<Entity> _createdEntities = new();
    private readonly List<Entity> _updatedEntities = new();
    private readonly List<(string EntityName, Guid Id)> _deletedEntities = new();
    private readonly List<AssociateRequest> _associateRequests = new();
    private readonly List<DisassociateRequest> _disassociateRequests = new();

    private Guid _appA1Id;
    private Guid _appA2Id;
    private Guid _libA1Id;
    private Guid _libA2Id;
    private int _previousWaitScalePercent;
    private string _tempWorkspace = null!;

    private int TotalWriteCount =>
        _createdEntities.Count + _updatedEntities.Count + _deletedEntities.Count
        + _associateRequests.Count + _disassociateRequests.Count;

    [TestInitialize]
    public void Setup()
    {
        _previousWaitScalePercent = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _tempWorkspace = Path.Combine(Path.GetTempPath(), "devkit_cmd_5b_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempWorkspace);

        _fake = new FakeSdkClient();
        _accountMeta = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"));
        _appActions.Clear();
        _appActionRules.Clear();
        _ruleLinks.Clear();
        _appModules.Clear();
        _canvasApps.Clear();
        _appModuleComponents.Clear();
        _publishers.Clear();
        _solutions.Clear();
        _componentDefinitions.Clear();
        _createdEntities.Clear();
        _updatedEntities.Clear();
        _deletedEntities.Clear();
        _associateRequests.Clear();
        _disassociateRequests.Clear();

        _appA1Id = Guid.NewGuid();
        _appA2Id = Guid.NewGuid();
        _libA1Id = Guid.NewGuid();
        _libA2Id = Guid.NewGuid();

        _appModules.Add(new Entity("appmodule", _appA1Id)
        {
            ["appmoduleidunique"] = _appA1Id,
            ["name"] = "Sales Hub A1",
            ["uniquename"] = "saleshub_a1"
        });
        _appModules.Add(new Entity("appmodule", _appA2Id)
        {
            ["appmoduleidunique"] = _appA2Id,
            ["name"] = "Service Hub A2",
            ["uniquename"] = "servicehub_a2"
        });

        _canvasApps.Add(new Entity("canvasapp", _libA1Id)
        {
            ["canvasappid"] = _libA1Id,
            ["name"] = "cust_saleshub_cmdlib",
            ["displayname"] = "Sales Hub Command Library",
            ["canvasapptype"] = new OptionSetValue(1) // Component Library
        });
        _canvasApps.Add(new Entity("canvasapp", _libA2Id)
        {
            ["canvasappid"] = _libA2Id,
            ["name"] = "cust_servicehub_cmdlib",
            ["displayname"] = "Service Hub Command Library",
            ["canvasapptype"] = new OptionSetValue(1) // Component Library
        });

        _appModuleComponents.Add(new Entity("appmodulecomponent", Guid.NewGuid())
        {
            ["objectid"] = _libA1Id,
            ["appmoduleidunique"] = new EntityReference("appmodule", _appA1Id),
            ["componenttype"] = new OptionSetValue(300)
        });
        _appModuleComponents.Add(new Entity("appmodulecomponent", Guid.NewGuid())
        {
            ["objectid"] = _libA2Id,
            ["appmoduleidunique"] = new EntityReference("appmodule", _appA2Id),
            ["componenttype"] = new OptionSetValue(300)
        });

        var publisherId = Guid.NewGuid();
        _publishers.Add(new Entity("publisher", publisherId)
        {
            ["customizationprefix"] = "cust",
            ["customizationoptionvalueprefix"] = 10000
        });

        _solutions.Add(new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "custom_solution",
            ["friendlyname"] = "Custom Solution",
            ["ismanaged"] = false,
            ["publisherid"] = new EntityReference("publisher", publisherId)
        });

        _componentDefinitions.Add(new Entity("solutioncomponentdefinition", Guid.NewGuid())
        {
            ["solutioncomponenttype"] = 10412,
            ["primaryentityname"] = "appaction",
            ["name"] = "App Action"
        });

        _entityRecord = new Entity("entity", Guid.NewGuid()) { ["logicalname"] = "account" };

        _fake.OnExecute = ExecuteHandler;
        _fake.OnRetrieveMultiple = RetrieveMultipleHandler;
        _fake.OnRetrieve = (entityName, id, _) => entityName switch
        {
            "appmodule" => _appModules.Find(a => a.Id == id) ?? new Entity("appmodule", id),
            "publisher" => _publishers.Find(p => p.Id == id) ?? new Entity("publisher", id),
            "solution" => _solutions.Find(s => s.Id == id) ?? new Entity("solution", id),
            "appaction" => _appActions.Find(a => a.Id == id) ?? new Entity("appaction", id),
            "appactionrule" => _appActionRules.Find(r => r.Id == id) ?? new Entity("appactionrule", id),
            "canvasapp" => _canvasApps.Find(c => c.Id == id) ?? new Entity("canvasapp", id),
            _ => new Entity(entityName, id)
        };
        _fake.OnCreate = entity =>
        {
            if (entity.Id == Guid.Empty)
                entity.Id = Guid.NewGuid();
            _createdEntities.Add(entity);
            if (entity.LogicalName == "appaction")
                _appActions.Add(entity);
            else if (entity.LogicalName == "appactionrule")
                _appActionRules.Add(entity);
            return entity.Id;
        };
        _fake.OnUpdate = entity =>
        {
            _updatedEntities.Add(entity);
            var targetList = entity.LogicalName == "appactionrule" ? _appActionRules : _appActions;
            var stored = targetList.Find(a => a.Id == entity.Id);
            if (stored != null)
            {
                foreach (var attr in entity.Attributes)
                    stored[attr.Key] = attr.Value;
            }
        };
        _fake.OnDelete = (entityName, id) =>
        {
            _deletedEntities.Add((entityName, id));
            if (entityName == "appaction")
                _appActions.RemoveAll(a => a.Id == id);
            else if (entityName == "appactionrule")
                _appActionRules.RemoveAll(r => r.Id == id);
        };
    }

    [TestCleanup]
    public void Cleanup()
    {
        _fake.Dispose();
        MetadataOperationWaitHelper.WaitScalePercent = _previousWaitScalePercent;
        try { if (Directory.Exists(_tempWorkspace)) Directory.Delete(_tempWorkspace, recursive: true); } catch { }
    }

    private OrganizationResponse ExecuteHandler(OrganizationRequest request)
    {
        switch (request)
        {
            case RetrieveAllEntitiesRequest:
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { _accountMeta } } };
            case RetrieveEntityRequest:
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = _accountMeta } };
            case AssociateRequest assoc:
                _associateRequests.Add(assoc);
                if (assoc.Target.LogicalName == "appaction" && assoc.RelatedEntities != null)
                {
                    foreach (var rel in assoc.RelatedEntities)
                        _ruleLinks.Add((assoc.Target.Id, rel.Id));
                }
                return new AssociateResponse();
            case DisassociateRequest disassoc:
                _disassociateRequests.Add(disassoc);
                if (disassoc.Target.LogicalName == "appaction" && disassoc.RelatedEntities != null)
                {
                    foreach (var rel in disassoc.RelatedEntities)
                        _ruleLinks.RemoveAll(l => l.CommandId == disassoc.Target.Id && l.RuleId == rel.Id);
                }
                return new DisassociateResponse();
            case PublishXmlRequest:
                return new OrganizationResponse();
            default:
                return new OrganizationResponse();
        }
    }

    private EntityCollection RetrieveMultipleHandler(QueryBase query)
    {
        if (query is FetchExpression fe)
        {
            var fetch = fe.Query;
            if (fetch.Contains("entity name='appaction'"))
            {
                if (fetch.Contains("condition attribute='appactionid'"))
                {
                    var idValue = ExtractFetchConditionValue(fetch, "appactionid");
                    var match = _appActions.FirstOrDefault(a => a.Id == Guid.Parse(idValue));
                    return match != null ? new EntityCollection(new[] { match }) : new EntityCollection();
                }
                if (fetch.Contains("condition attribute='parentappactionid'"))
                {
                    var parentId = Guid.Parse(ExtractFetchConditionValue(fetch, "parentappactionid"));
                    var children = _appActions
                        .Where(a => a.GetAttributeValue<EntityReference>("parentappactionid")?.Id == parentId)
                        .OrderBy(a => Convert.ToInt32(a.Contains("sequence") ? a["sequence"] : 0))
                        .ToList();
                    return new EntityCollection(children);
                }
                return new EntityCollection(_appActions);
            }
            if (fetch.Contains("entity name='appactionrule'"))
            {
                if (fetch.Contains("condition attribute='appactionid'"))
                {
                    var cmdId = Guid.Parse(ExtractFetchConditionValue(fetch, "appactionid"));
                    var linkedIds = _ruleLinks.Where(l => l.CommandId == cmdId).Select(l => l.RuleId).ToHashSet();
                    var rules = _appActionRules.Where(r => linkedIds.Contains(r.Id)).ToList();
                    return new EntityCollection(rules);
                }
                return new EntityCollection(_appActionRules);
            }
            if (fetch.Contains("entity name='entity'"))
                return new EntityCollection(new[] { _entityRecord });
            return new EntityCollection();
        }

        if (query is QueryExpression qe)
        {
            if (qe.EntityName == "canvasapp")
            {
                var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "canvasappid");
                if (idCond?.Values.Count > 0 && idCond.Values[0] is Guid gid)
                    return new EntityCollection(_canvasApps.Where(c => c.Id == gid).ToList());
                return new EntityCollection(_canvasApps);
            }
            if (qe.EntityName == "appmodulecomponent")
            {
                var objCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "objectid");
                if (objCond?.Values.Count > 0 && objCond.Values[0] is Guid objId)
                    return new EntityCollection(_appModuleComponents.Where(c => c.GetAttributeValue<Guid?>("objectid") == objId).ToList());
                return new EntityCollection(_appModuleComponents);
            }
            if (qe.EntityName == "appactionrule")
            {
                var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "appactionruleid");
                if (idCond?.Values.Count > 0 && idCond.Values[0] is Guid rid)
                    return new EntityCollection(_appActionRules.Where(r => r.Id == rid).ToList());
                return new EntityCollection(_appActionRules);
            }
            if (qe.EntityName == "appaction")
            {
                // Linked owners query via appaction_appactionrule_classicrules
                var ruleLink = qe.LinkEntities.FirstOrDefault(le => le.LinkToEntityName == "appaction_appactionrule_classicrules");
                if (ruleLink != null)
                {
                    var ruleCond = ruleLink.LinkCriteria.Conditions.FirstOrDefault(c => c.AttributeName == "appactionruleid");
                    if (ruleCond?.Values.Count > 0 && ruleCond.Values[0] is Guid ruleGuid)
                    {
                        var ownerIds = _ruleLinks.Where(l => l.RuleId == ruleGuid).Select(l => l.CommandId).ToHashSet();
                        return new EntityCollection(_appActions.Where(a => ownerIds.Contains(a.Id)).ToList());
                    }
                }
                var parentCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "parentappactionid");
                if (parentCond?.Values.Count > 0 && parentCond.Values[0] is Guid parentGuid)
                {
                    return new EntityCollection(_appActions.Where(a => a.GetAttributeValue<EntityReference>("parentappactionid")?.Id == parentGuid).ToList());
                }
                return new EntityCollection(_appActions);
            }
            if (qe.EntityName == "appmodule")
                return new EntityCollection(_appModules);
            if (qe.EntityName == "solution")
                return new EntityCollection(_solutions);
            if (qe.EntityName == "solutioncomponentdefinition")
                return new EntityCollection(_componentDefinitions);
        }

        return new EntityCollection();
    }

    private static string ExtractFetchConditionValue(string fetch, string attributeName) =>
        fetch.Split(new[] { $"condition attribute='{attributeName}'" }, StringSplitOptions.None)[1]
            .Split(new[] { "value='" }, StringSplitOptions.None)[1]
            .Split('\'')[0];

    private ManageCommandTool NewTool(bool dryRun = false, bool bypassElicitation = true)
    {
        var ctx = new McpExecutionContext(dryRun, null, bypassElicitation);
        return new ManageCommandTool(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, ctx)
        {
            EnvironmentLabel = "test-env",
            EnvironmentHost = "test.crm.dynamics.com",
            WorkspaceFolder = _tempWorkspace
        };
    }

    private Entity SeedJavaScriptCommand(Guid appId, string label = "JS Button", int location = 0, Guid? parentId = null)
    {
        var cmd = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = $"cust.account.{label.Replace(" ", "")}.Form.Button",
            ["uniquename"] = $"cust__account_{Guid.NewGuid():N}",
            ["buttonlabeltext"] = label,
            ["context"] = new OptionSetValue(1),
            ["contextvalue"] = "account",
            ["location"] = new OptionSetValue(location),
            ["type"] = new OptionSetValue(0),
            ["origin"] = new OptionSetValue(0),
            ["statecode"] = new OptionSetValue(0),
            ["sequence"] = 100m,
            ["hidden"] = false,
            ["ismanaged"] = false,
            ["appmoduleid"] = new EntityReference("appmodule", appId),
            ["onclickeventtype"] = new OptionSetValue(2), // JavaScript
            ["onclickeventjavascriptwebresourceid"] = new EntityReference("webresource", Guid.NewGuid()) { Name = "cust_/scripts/account.js" },
            ["onclickeventjavascriptfunctionname"] = "Contoso.Account.onApprove",
            ["visibilitytype"] = new OptionSetValue(0)
        };
        if (parentId.HasValue)
            cmd["parentappactionid"] = new EntityReference("appaction", parentId.Value);
        _appActions.Add(cmd);
        return cmd;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // L344.1: Power Fx onclick binding
    // ═══════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task L344_1_OnClickFormula_Create_SameAppComponentLibrary_SavesAndReadsBackBinding()
    {
        var res = await NewTool().manage_command_async(
            action: "create",
            entity_name: "account",
            location: "form",
            app_id: _appA1Id.ToString("D"),
            label: "Approve Formula",
            onclick_type: "formula",
            formula_component_library_id: _libA1Id.ToString("D"),
            formula_component_name: "AccountCommandBar_1",
            formula_function_name: "Approve_OnSelect");

        Assert.IsFalse(res.IsError == true, res.GetText());
        Assert.AreEqual(1, _createdEntities.Count);

        var saved = _createdEntities[0];
        Assert.AreEqual(1, saved.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value);
        Assert.AreEqual(_libA1Id, saved.GetAttributeValue<EntityReference>("onclickeventformulacomponentlibraryid")?.Id);
        Assert.AreEqual("AccountCommandBar_1", saved.GetAttributeValue<string>("onclickeventformulacomponentname"));
        Assert.AreEqual("Approve_OnSelect", saved.GetAttributeValue<string>("onclickeventformulafunctionname"));

        // Verify read-back in create response
        var json = res.StructuredContent!.Value;
        var cmdJson = json.GetProperty("commands")[0];
        Assert.AreEqual("Formula", cmdJson.GetProperty("onClickEventType").GetString());
        Assert.AreEqual(_libA1Id.ToString("D"), cmdJson.GetProperty("onClickComponentLibraryId").GetString());
        Assert.AreEqual("AccountCommandBar_1", cmdJson.GetProperty("onClickComponentName").GetString());
        Assert.AreEqual("Approve_OnSelect", cmdJson.GetProperty("onClickFunctionName").GetString());

        // Verify detail also reads back full binding
        var detail = await NewTool().manage_command_async(action: "detail", command_id: saved.Id.ToString("D"));
        Assert.IsFalse(detail.IsError == true, detail.GetText());
        var detailCmd = detail.StructuredContent!.Value.GetProperty("commands")[0];
        Assert.AreEqual("AccountCommandBar_1", detailCmd.GetProperty("onClickComponentName").GetString());
        Assert.AreEqual("Approve_OnSelect", detailCmd.GetProperty("onClickFunctionName").GetString());
    }

    [TestMethod]
    public async Task L344_1_OnClickFormula_Update_CommandInA1_LibraryInA2_RejectsAndPreservesExistingOnClick()
    {
        // Spec example: command=C1 belongs to A1, library belongs to A2 -> reject, 0 writes, existing onclick preserved
        var c1 = SeedJavaScriptCommand(_appA1Id, "C1 Command");

        var res = await NewTool().manage_command_async(
            action: "update",
            command_id: c1.Id.ToString("D"),
            onclick_type: "formula",
            formula_component_library_id: _libA2Id.ToString("D"),
            formula_component_name: "ServiceHubComponent",
            formula_function_name: "OnSelect");

        Assert.IsTrue(res.IsError == true, "Cross-app Component Library binding must be rejected.");
        StringAssert.Contains(res.GetText(), "different app");
        Assert.AreEqual(0, TotalWriteCount, "Rejected cross-app binding must perform zero write requests.");
        // Existing JavaScript onclick on C1 must be completely preserved
        Assert.AreEqual(2, c1.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value);
        Assert.AreEqual("Contoso.Account.onApprove", c1.GetAttributeValue<string>("onclickeventjavascriptfunctionname"));
    }

    [TestMethod]
    public async Task L344_1_OnClickFormula_RawPowerFxInPayloadOrNameFields_RejectedWithZeroWrites()
    {
        var c1 = SeedJavaScriptCommand(_appA1Id, "C1 Command");

        // 1. Passing raw Power Fx via powerfx_formula
        var rawPayloadRes = await NewTool().manage_command_async(
            action: "update",
            command_id: c1.Id.ToString("D"),
            onclick_type: "formula",
            formula_component_library_id: _libA1Id.ToString("D"),
            formula_component_name: "AccountCommandBar_1",
            formula_function_name: "Approve_OnSelect",
            powerfx_formula: "Set(varApproved, true); Notify(\"Done\")");

        Assert.IsTrue(rawPayloadRes.IsError == true);
        StringAssert.Contains(rawPayloadRes.GetText(), "Command Designer");
        Assert.AreEqual(0, TotalWriteCount);

        // 2. Trying to smuggle raw Power Fx into formula_function_name
        var rawNameRes = await NewTool().manage_command_async(
            action: "update",
            command_id: c1.Id.ToString("D"),
            onclick_type: "formula",
            formula_component_library_id: _libA1Id.ToString("D"),
            formula_component_name: "AccountCommandBar_1",
            formula_function_name: "Navigate(HomeScreen)");

        Assert.IsTrue(rawNameRes.IsError == true);
        StringAssert.Contains(rawNameRes.GetText(), "raw Power Fx");
        Assert.AreEqual(0, TotalWriteCount);
        Assert.AreEqual(2, c1.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value);
    }

    [TestMethod]
    public async Task L344_1_OnClickFormula_MissingLibraryBinding_RejectedNotMarkedComplete()
    {
        var res = await NewTool().manage_command_async(
            action: "create",
            entity_name: "account",
            location: "form",
            app_id: _appA1Id.ToString("D"),
            label: "Incomplete Formula",
            onclick_type: "formula");

        Assert.IsTrue(res.IsError == true, "Setting onclick_type='formula' without library binding must be rejected.");
        StringAssert.Contains(res.GetText(), "formula_component_library_id");
        Assert.AreEqual(0, TotalWriteCount);
    }

    [TestMethod]
    public async Task L344_1_OnClickFormula_DryRun_ValidatesAndPerformsZeroWrites()
    {
        var res = await NewTool(dryRun: true).manage_command_async(
            action: "create",
            entity_name: "account",
            location: "form",
            app_id: _appA1Id.ToString("D"),
            label: "DryRun Formula",
            onclick_type: "formula",
            formula_component_library_id: _libA1Id.ToString("D"),
            formula_component_name: "AccountCommandBar_1",
            formula_function_name: "Approve_OnSelect");

        Assert.IsFalse(res.IsError == true, res.GetText());
        Assert.AreEqual("not_executed", res.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, TotalWriteCount);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // L345.1: Separate Power Fx visibility & classic appactionrule authoring
    // ═══════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task L345_1_SetVisibility_Formula_PreservesExistingJavaScriptOnClickAndReadsBack()
    {
        var jsCmd = SeedJavaScriptCommand(_appA1Id, "Approve JS");

        var res = await NewTool().manage_command_async(
            action: "set_visibility",
            command_id: jsCmd.Id.ToString("D"),
            visibility_type: "formula",
            visibility_component_library_id: _libA1Id.ToString("D"),
            visibility_component_name: "AccountCommandBar_1",
            visibility_function_name: "Approve_Visible");

        Assert.IsFalse(res.IsError == true, res.GetText());
        Assert.AreEqual(1, _updatedEntities.Count);

        // Update entity must NOT touch onclick attributes
        Assert.IsFalse(_updatedEntities[0].Contains("onclickeventtype"));
        Assert.IsFalse(_updatedEntities[0].Contains("onclickeventjavascriptfunctionname"));

        // Stored command retains JavaScript onclick AND has verified Power Fx visibility binding
        Assert.AreEqual(2, jsCmd.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value);
        Assert.AreEqual("Contoso.Account.onApprove", jsCmd.GetAttributeValue<string>("onclickeventjavascriptfunctionname"));
        Assert.AreEqual(1, jsCmd.GetAttributeValue<OptionSetValue>("visibilitytype")?.Value);
        Assert.AreEqual(_libA1Id, jsCmd.GetAttributeValue<EntityReference>("visibilityformulacomponentlibraryid")?.Id);
        Assert.AreEqual("AccountCommandBar_1", jsCmd.GetAttributeValue<string>("visibilityformulacomponentname"));
        Assert.AreEqual("Approve_Visible", jsCmd.GetAttributeValue<string>("visibilityformulafunctionname"));

        var cmdJson = res.StructuredContent!.Value.GetProperty("commands")[0];
        Assert.AreEqual("JavaScript", cmdJson.GetProperty("onClickEventType").GetString());
        Assert.AreEqual("Formula", cmdJson.GetProperty("visibilityType").GetString());
        Assert.AreEqual("Approve_Visible", cmdJson.GetProperty("visibilityFunctionName").GetString());
    }

    [TestMethod]
    public async Task L345_1_SetVisibility_WrongAppLibrary_RejectedWithZeroWrites()
    {
        var jsCmd = SeedJavaScriptCommand(_appA1Id, "Approve JS");

        var res = await NewTool().manage_command_async(
            action: "set_visibility",
            command_id: jsCmd.Id.ToString("D"),
            visibility_type: "formula",
            visibility_component_library_id: _libA2Id.ToString("D"),
            visibility_component_name: "ServiceHubComponent",
            visibility_function_name: "Approve_Visible");

        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(res.GetText(), "different app");
        Assert.AreEqual(0, TotalWriteCount);
        Assert.AreEqual(0, jsCmd.GetAttributeValue<OptionSetValue>("visibilitytype")?.Value);
    }

    [TestMethod]
    public async Task L345_1_ClassicRule_CreateUpdateDelete_PreservesJavaScriptAndOtherRules()
    {
        var jsCmd = SeedJavaScriptCommand(_appA1Id, "Approve JS");
        var otherCmd = SeedJavaScriptCommand(_appA1Id, "Other JS");

        // Seed an existing EnableRule on jsCmd (and shared with otherCmd)
        var existingEnableRule = new Entity("appactionrule", Guid.NewGuid())
        {
            ["name"] = "ExistingEnableRule",
            ["uniquename"] = "cust_existing_enable",
            ["type"] = new OptionSetValue(0),
            ["definition"] = "<EnableRule Id=\"cust.Existing\"><FormStateRule State=\"Existing\"/></EnableRule>",
            ["contextvalue"] = "account",
            ["ismanaged"] = false
        };
        _appActionRules.Add(existingEnableRule);
        _ruleLinks.Add((jsCmd.Id, existingEnableRule.Id));
        _ruleLinks.Add((otherCmd.Id, existingEnableRule.Id));

        // 1. Create a new DisplayRule via create_rule
        var createRes = await NewTool().manage_command_async(
            action: "create_rule",
            command_id: jsCmd.Id.ToString("D"),
            rule_name: "AccountActiveDisplayRule",
            rule_type: "display",
            rule_definition: "<DisplayRule Id=\"cust.AccountActive\"><ValueRule Field=\"statecode\" Value=\"0\"/></DisplayRule>");

        Assert.IsFalse(createRes.IsError == true, createRes.GetText());
        var newRuleId = Guid.Parse(createRes.StructuredContent!.Value.GetProperty("ruleId").GetString()!);
        Assert.AreEqual(1, _associateRequests.Count);
        Assert.AreEqual("appaction_appactionrule_classicrules", _associateRequests[0].Relationship.SchemaName);
        Assert.AreEqual(2, jsCmd.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value);
        Assert.AreEqual("Contoso.Account.onApprove", jsCmd.GetAttributeValue<string>("onclickeventjavascriptfunctionname"));
        Assert.AreEqual(2, createRes.StructuredContent!.Value.GetProperty("rules").GetArrayLength(), "Both existing EnableRule and new DisplayRule must be present.");

        // 2. Update only the new DisplayRule
        var updateRes = await NewTool().manage_command_async(
            action: "update_rule",
            command_id: jsCmd.Id.ToString("D"),
            rule_id: newRuleId.ToString("D"),
            rule_definition: "<DisplayRule Id=\"cust.AccountActive\"><ValueRule Field=\"statecode\" Value=\"1\"/></DisplayRule>");

        Assert.IsFalse(updateRes.IsError == true, updateRes.GetText());
        Assert.AreEqual("<EnableRule Id=\"cust.Existing\"><FormStateRule State=\"Existing\"/></EnableRule>",
            existingEnableRule.GetAttributeValue<string>("definition"), "Unedited rule must remain untouched.");

        // 3. Delete exclusive DisplayRule -> disassociated AND deleted
        var deleteExclusiveRes = await NewTool().manage_command_async(
            action: "delete_rule",
            command_id: jsCmd.Id.ToString("D"),
            rule_id: newRuleId.ToString("D"));

        Assert.IsFalse(deleteExclusiveRes.IsError == true, deleteExclusiveRes.GetText());
        Assert.IsTrue(_deletedEntities.Any(d => d.EntityName == "appactionrule" && d.Id == newRuleId));

        // 4. Delete shared EnableRule from jsCmd -> disassociated ONLY, rule record preserved for otherCmd
        var deleteSharedRes = await NewTool().manage_command_async(
            action: "delete_rule",
            command_id: jsCmd.Id.ToString("D"),
            rule_id: existingEnableRule.Id.ToString("D"));

        Assert.IsFalse(deleteSharedRes.IsError == true, deleteSharedRes.GetText());
        Assert.IsFalse(_deletedEntities.Any(d => d.EntityName == "appactionrule" && d.Id == existingEnableRule.Id),
            "Shared rule must NOT be deleted when still linked to another command.");
        Assert.IsTrue(_ruleLinks.Any(l => l.CommandId == otherCmd.Id && l.RuleId == existingEnableRule.Id));
        Assert.AreEqual("Contoso.Account.onApprove", jsCmd.GetAttributeValue<string>("onclickeventjavascriptfunctionname"));
    }

    [TestMethod]
    public async Task L345_1_ClassicRule_RawPowerFxDefinition_AndWrongLibrary_RejectedWithZeroWrites()
    {
        var jsCmd = SeedJavaScriptCommand(_appA1Id, "Approve JS");

        // Reject raw Power Fx in classic appactionrule.definition
        var rawPfxRes = await NewTool().manage_command_async(
            action: "create_rule",
            command_id: jsCmd.Id.ToString("D"),
            rule_name: "BadPfxRule",
            rule_type: "display",
            rule_definition: "Self.Selected.Item.StateCode = 0");

        Assert.IsTrue(rawPfxRes.IsError == true);
        StringAssert.Contains(rawPfxRes.GetText(), "classic XML or JSON");
        Assert.AreEqual(0, TotalWriteCount);

        // Reject rule bound to a library in a different app (A2 != A1)
        var wrongLibRes = await NewTool().manage_command_async(
            action: "create_rule",
            command_id: jsCmd.Id.ToString("D"),
            rule_name: "WrongLibRule",
            rule_type: "display",
            rule_definition: "<DisplayRule Id=\"cust.Rule\"/>",
            visibility_component_library_id: _libA2Id.ToString("D"));

        Assert.IsTrue(wrongLibRes.IsError == true);
        StringAssert.Contains(wrongLibRes.GetText(), "different app");
        Assert.AreEqual(0, TotalWriteCount);
    }

    [TestMethod]
    public async Task L345_1_RuleAndVisibility_DryRun_PerformsZeroWrites()
    {
        var jsCmd = SeedJavaScriptCommand(_appA1Id, "Approve JS");

        var visDry = await NewTool(dryRun: true).manage_command_async(
            action: "set_visibility",
            command_id: jsCmd.Id.ToString("D"),
            visibility_type: "formula",
            visibility_component_library_id: _libA1Id.ToString("D"),
            visibility_component_name: "AccountCommandBar_1",
            visibility_function_name: "Approve_Visible");

        Assert.IsFalse(visDry.IsError == true, visDry.GetText());
        Assert.AreEqual("not_executed", visDry.StructuredContent!.Value.GetProperty("status").GetString());

        var ruleDry = await NewTool(dryRun: true).manage_command_async(
            action: "create_rule",
            command_id: jsCmd.Id.ToString("D"),
            rule_name: "DryRunRule",
            rule_type: "enable",
            rule_definition: "<EnableRule Id=\"cust.Dry\"/>");

        Assert.IsFalse(ruleDry.IsError == true, ruleDry.GetText());
        Assert.AreEqual("not_executed", ruleDry.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, TotalWriteCount);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // L345.2: Independent Group CRUD (appaction type=3)
    // ═══════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task L345_2_Group_CreateAndReorder_PreservesChildCommandsAndReadsBackOrder()
    {
        var createRes = await NewTool().manage_command_async(
            action: "create_group",
            entity_name: "account",
            location: "form",
            app_id: _appA1Id.ToString("D"),
            label: "Approval Group",
            sequence: 200,
            button_sequence_priority: 5);

        Assert.IsFalse(createRes.IsError == true, createRes.GetText());
        var groupId = Guid.Parse(createRes.StructuredContent!.Value.GetProperty("commandId").GetString()!);
        var groupEntity = _appActions.Single(a => a.Id == groupId);
        Assert.AreEqual(3, groupEntity.GetAttributeValue<OptionSetValue>("type")?.Value);
        Assert.AreEqual(0, groupEntity.GetAttributeValue<OptionSetValue>("location")?.Value);
        Assert.AreEqual(5, groupEntity.GetAttributeValue<int>("buttonsequencepriority"));

        // Seed 2 child commands under this group
        var child1 = SeedJavaScriptCommand(_appA1Id, "Approve", location: 0, parentId: groupId);
        var child2 = SeedJavaScriptCommand(_appA1Id, "Reject", location: 0, parentId: groupId);

        // Reorder group (sequence + button_sequence_priority + label)
        var reorderRes = await NewTool().manage_command_async(
            action: "reorder_group",
            command_id: groupId.ToString("D"),
            label: "Approval Actions",
            sequence: 500,
            button_sequence_priority: 10);

        Assert.IsFalse(reorderRes.IsError == true, reorderRes.GetText());
        Assert.AreEqual(500m, groupEntity.GetAttributeValue<decimal>("sequence"));
        Assert.AreEqual(10, groupEntity.GetAttributeValue<int>("buttonsequencepriority"));
        Assert.AreEqual("Approval Actions", groupEntity.GetAttributeValue<string>("buttonlabeltext"));

        // Child commands remain attached to the group and are returned in read-back
        Assert.AreEqual(groupId, child1.GetAttributeValue<EntityReference>("parentappactionid")?.Id);
        Assert.AreEqual(groupId, child2.GetAttributeValue<EntityReference>("parentappactionid")?.Id);
        var groupJson = reorderRes.StructuredContent!.Value.GetProperty("commands")[0];
        Assert.AreEqual(500, groupJson.GetProperty("sequence").GetInt32());
        Assert.AreEqual(10, groupJson.GetProperty("buttonSequencePriority").GetInt32());
        Assert.AreEqual(2, groupJson.GetProperty("children").GetArrayLength());
    }

    [TestMethod]
    public async Task L345_2_Group_Update_AttemptToChangeLocation_RejectedWithZeroWrites()
    {
        var group = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "cust.account.Grp.Form.Group",
            ["buttonlabeltext"] = "Grp",
            ["type"] = new OptionSetValue(3),
            ["location"] = new OptionSetValue(0),
            ["contextvalue"] = "account",
            ["appmoduleid"] = new EntityReference("appmodule", _appA1Id),
            ["sequence"] = 10000m,
            ["ismanaged"] = false
        };
        _appActions.Add(group);

        var res = await NewTool().manage_command_async(
            action: "update_group",
            command_id: group.Id.ToString("D"),
            location: "main_grid",
            sequence: 20000);

        Assert.IsTrue(res.IsError == true, "Changing location on update_group must be rejected (location is create-only).");
        StringAssert.Contains(res.GetText(), "create-only");
        Assert.AreEqual(0, TotalWriteCount);
        Assert.AreEqual(0, group.GetAttributeValue<OptionSetValue>("location")?.Value);
    }

    [TestMethod]
    public async Task L345_2_Group_Update_CycleAndInvalidParentContainer_RejectedWithZeroWrites()
    {
        var groupA = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "cust.account.GroupA.Form.Group",
            ["type"] = new OptionSetValue(3),
            ["location"] = new OptionSetValue(0),
            ["contextvalue"] = "account",
            ["appmoduleid"] = new EntityReference("appmodule", _appA1Id),
            ["sequence"] = 100m
        };
        var groupB = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "cust.account.GroupB.Form.Group",
            ["type"] = new OptionSetValue(3),
            ["location"] = new OptionSetValue(0),
            ["contextvalue"] = "account",
            ["appmoduleid"] = new EntityReference("appmodule", _appA1Id),
            ["parentappactionid"] = new EntityReference("appaction", groupA.Id),
            ["sequence"] = 200m
        };
        var stdButton = SeedJavaScriptCommand(_appA1Id, "Standard Button", location: 0);
        var otherAppGroup = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "cust.account.OtherApp.Form.Group",
            ["type"] = new OptionSetValue(3),
            ["location"] = new OptionSetValue(0),
            ["contextvalue"] = "account",
            ["appmoduleid"] = new EntityReference("appmodule", _appA2Id),
            ["sequence"] = 300m
        };
        _appActions.Add(groupA);
        _appActions.Add(groupB);
        _appActions.Add(otherAppGroup);

        // 1. Self cycle: groupA -> groupA
        var selfCycle = await NewTool().manage_command_async(
            action: "update_group",
            command_id: groupA.Id.ToString("D"),
            parent_appaction_id: groupA.Id.ToString("D"));
        Assert.IsTrue(selfCycle.IsError == true);
        StringAssert.Contains(selfCycle.GetText(), "Cycle detected");

        // 2. Indirect cycle: groupA -> groupB (while groupB -> groupA)
        var indirectCycle = await NewTool().manage_command_async(
            action: "update_group",
            command_id: groupA.Id.ToString("D"),
            parent_appaction_id: groupB.Id.ToString("D"));
        Assert.IsTrue(indirectCycle.IsError == true);
        StringAssert.Contains(indirectCycle.GetText(), "Cycle detected");

        // 3. Invalid container type (Standard button = 0)
        var invalidContainer = await NewTool().manage_command_async(
            action: "update_group",
            command_id: groupA.Id.ToString("D"),
            parent_appaction_id: stdButton.Id.ToString("D"));
        Assert.IsTrue(invalidContainer.IsError == true);
        StringAssert.Contains(invalidContainer.GetText(), "not a valid container");

        // 4. Parent in different app
        var crossAppParent = await NewTool().manage_command_async(
            action: "update_group",
            command_id: groupA.Id.ToString("D"),
            parent_appaction_id: otherAppGroup.Id.ToString("D"));
        Assert.IsTrue(crossAppParent.IsError == true);
        StringAssert.Contains(crossAppParent.GetText(), "different app");

        Assert.AreEqual(0, TotalWriteCount);
    }

    [TestMethod]
    public async Task L345_2_Group_Delete_WithDependentChildren_RefusesWithoutImplicitCascade_ThenDeletesWhenEmpty()
    {
        var group = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "cust.account.Grp.Form.Group",
            ["buttonlabeltext"] = "Approval Group",
            ["type"] = new OptionSetValue(3),
            ["location"] = new OptionSetValue(0),
            ["contextvalue"] = "account",
            ["appmoduleid"] = new EntityReference("appmodule", _appA1Id),
            ["sequence"] = 10000m,
            ["ismanaged"] = false
        };
        _appActions.Add(group);
        var child = SeedJavaScriptCommand(_appA1Id, "Child Action", location: 0, parentId: group.Id);

        // 1. Refuse delete when group still has child command (no implicit cascade)
        var blockedRes = await NewTool().manage_command_async(
            action: "delete_group",
            command_id: group.Id.ToString("D"));

        Assert.IsTrue(blockedRes.IsError == true);
        StringAssert.Contains(blockedRes.GetText(), "dependent child command");
        StringAssert.Contains(blockedRes.GetText(), "Child Action");
        Assert.AreEqual(0, TotalWriteCount);

        // 2. Detach child -> dry-run delete_group performs 0 writes
        child["parentappactionid"] = null;
        var dryRes = await NewTool(dryRun: true).manage_command_async(
            action: "delete_group",
            command_id: group.Id.ToString("D"));
        Assert.IsFalse(dryRes.IsError == true, dryRes.GetText());
        Assert.AreEqual("not_executed", dryRes.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, TotalWriteCount);

        // 3. Delete empty group succeeds with backup
        var delRes = await NewTool().manage_command_async(
            action: "delete_group",
            command_id: group.Id.ToString("D"));
        Assert.IsFalse(delRes.IsError == true, delRes.GetText());
        Assert.AreEqual(1, _deletedEntities.Count);
        Assert.AreEqual(group.Id, _deletedEntities[0].Id);
        Assert.IsTrue(_appActions.Any(a => a.Id == child.Id), "Detached child command must remain intact.");
        var backupPath = delRes.StructuredContent!.Value.GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
        Assert.IsTrue(File.Exists(backupPath));
    }

    [TestMethod]
    public async Task VerifyComponentLibraryBelongsToApp_DoesNotSelectNonExistentCanvasAppUniqueName()
    {
        var canvasColumns = new List<string>();
        var prevHandler = _fake.OnRetrieveMultiple;
        _fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe && qe.EntityName == "canvasapp")
                canvasColumns.AddRange(qe.ColumnSet.Columns);
            return prevHandler!(q);
        };

        var res = await NewTool(dryRun: true).manage_command_async(
            action: "create",
            entity_name: "account",
            location: "form",
            app_id: _appA1Id.ToString("D"),
            label: "Formula Column Check",
            onclick_type: "formula",
            formula_component_library_id: _libA1Id.ToString("D"),
            formula_component_name: "AccountCommandBar_1",
            formula_function_name: "Approve_OnSelect");

        Assert.IsFalse(res.IsError == true, res.GetText());
        Assert.IsTrue(canvasColumns.Count > 0, "Expected canvasapp query to be executed.");
        Assert.IsFalse(
            canvasColumns.Any(c => string.Equals(c, "uniquename", StringComparison.OrdinalIgnoreCase)),
            "canvasapp query must not select non-existent 'uniquename' attribute (Dataverse 0x80041103).");
    }
}
