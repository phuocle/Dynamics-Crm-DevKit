#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetBusinessRules;

[TestClass]
public sealed class BusinessRuleValidatorAndAuthoringTests
{
    // ── Validator unit tests ────────────────────────────────────────────────

    [TestMethod]
    public void Validator_RelatedFieldDotPath_ReturnsRelatedFieldNotSupportedWithWorkaround()
    {
        var json = JsonNode.Parse("""
        {
          "name": "Related Email Check",
          "scope": "entity",
          "branches": [
            {
              "conditions": [
                { "field": "primarycontactid.emailaddress1", "operator": "null" }
              ],
              "actions": [
                { "type": "show_error", "field": "v4_string", "message": "Missing email" }
              ]
            }
          ]
        }
        """);

        var def = BusinessRuleDefinition.Parse(json, out var parseErrors);
        Assert.HasCount(0, parseErrors);
        var res = BusinessRuleValidator.Validate(def, "account", TestAccountMetadataProvider.CreateDefault());
        Assert.IsFalse(res.IsValid);
        var err = res.Errors.Single(e => e.Code == "RELATED_FIELD_NOT_SUPPORTED");
        StringAssert.Contains(err.Suggestion, "Power Fx");
        StringAssert.Contains(err.Suggestion, "raw_formula_definition");
    }

    [TestMethod]
    public void Validator_RejectsNameOver100_NestedBranch_UnsupportedColumns_ReadOnlyTarget()
    {
        var longName = new string('A', 101);
        var json = JsonNode.Parse($$"""
        {
          "name": "{{longName}}",
          "scope": "all_forms",
          "branches": [
            {
              "branches": [],
              "conditions": [
                { "field": "v4_multiselect", "operator": "not_null" },
                { "field": "devkit_brfile", "operator": "not_null" },
                { "field": "devkit_brimage", "operator": "equal", "value": "x" }
              ],
              "actions": [
                { "type": "set_value", "field": "devkit_primarycontactemailcalc", "value": "a@b.com" },
                { "type": "set_value", "field": "devkit_primarycontactjobtitlefx", "value": "CEO" }
              ]
            }
          ]
        }
        """);

        var def = BusinessRuleDefinition.Parse(json, out var parseErrors);
        var res = BusinessRuleValidator.Validate(def, "account", TestAccountMetadataProvider.CreateDefault(), parseErrors: parseErrors);
        Assert.IsFalse(res.IsValid);
        var codes = res.Errors.Select(e => e.Code).ToHashSet();
        Assert.Contains("NAME_TOO_LONG", codes);
        Assert.Contains("NESTED_BRANCH_NOT_SUPPORTED", codes);
        Assert.Contains("UNSUPPORTED_COLUMN_TYPE", codes);
        Assert.Contains("UNSUPPORTED_OPERATOR_FOR_TYPE", codes);
        Assert.Contains("READONLY_TARGET_FIELD", codes);
    }

    [TestMethod]
    public void Validator_EmitsWarnings_ForClientActionInEntityScope_MissingFormField_AndCyclicalRisk()
    {
        // Active Entity rule that writes v4_string
        var activeRule = new ExistingEntityBusinessRule(
            Guid.NewGuid(),
            "DKBR-A05",
            """<Activity xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow"><mxswa:GetEntityProperty Attribute="v4_optionset" /><mxswa:SetEntityProperty Attribute="v4_string" /></Activity>""");

        var entityJson = JsonNode.Parse("""
        {
          "name": "Overlap Entity Rule",
          "scope": "entity",
          "branches": [
            {
              "conditions": [{ "field": "v4_string", "operator": "not_null" }],
              "actions": [
                { "type": "lock", "field": "v4_string" },
                { "type": "set_value", "field": "v4_memo", "value": "x" }
              ]
            }
          ]
        }
        """);
        var entityDef = BusinessRuleDefinition.Parse(entityJson, out _);
        var entityRes = BusinessRuleValidator.Validate(entityDef, "account", TestAccountMetadataProvider.CreateDefault([activeRule]));
        Assert.IsTrue(entityRes.IsValid);
        Assert.IsTrue(entityRes.Warnings.Any(w => w.Code == "CLIENT_ACTION_IN_ENTITY_SCOPE"));
        Assert.IsTrue(entityRes.Warnings.Any(w => w.Code == "CYCLICAL_REFERENCE_RISK"));

        // Form scope with field not on form
        var formJson = JsonNode.Parse("""
        {
          "name": "Missing Field On Form",
          "scope": "form",
          "form": "Account DevKitV4",
          "branches": [
            {
              "conditions": [{ "field": "sic", "operator": "not_null" }],
              "actions": [{ "type": "lock", "field": "sic" }]
            }
          ]
        }
        """);
        var formDef = BusinessRuleDefinition.Parse(formJson, out _);
        var limitedFormFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "v4_string" };
        var formRes = BusinessRuleValidator.Validate(formDef, "account", TestAccountMetadataProvider.CreateDefault(formFields: limitedFormFields));
        Assert.IsTrue(formRes.IsValid);
        Assert.IsTrue(formRes.Warnings.Any(w => w.Code == "FIELD_NOT_ON_FORM"));
    }

    // ── ManageLogicTool end-to-end tests with FakeSdkClient ─────────────────

    [TestMethod]
    public async Task ManageLogic_BusinessRule_Validate_WorksInDryRunAndReturnsRuleText()
    {
        using var harness = new AuthoringHarness(dryRun: true);
        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "validate",
            entity_name: "account",
            payload: new JsonObject
            {
                ["definition"] = SampleSimpleRuleJson("DKBR-TEST-VALIDATE", "all_forms")
            });

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        Assert.IsTrue(root.GetProperty("valid").GetBoolean());
        Assert.AreEqual("complete", root.GetProperty("xamlParseStatus").GetString());
        StringAssert.Contains(root.GetProperty("ruleText").GetString(), "LOCK v4_string");
        Assert.IsFalse(root.TryGetProperty("xaml", out _), "Zero-XAML: validate must not return raw XAML.");
        Assert.IsFalse(root.TryGetProperty("xamlLength", out _), "Zero-XAML: validate must not return xamlLength.");
        Assert.HasCount(0, harness.CreatedEntities);
    }

    [TestMethod]
    public async Task ManageLogic_BusinessRule_Recommendation_UsesMessageAsDetailsFallback()
    {
        using var harness = new AuthoringHarness(dryRun: true);
        var def = JsonNode.Parse("""
        {
          "name": "DKBR-REC-MESSAGE-FALLBACK",
          "scope": "all_forms",
          "branches": [
            {
              "conditions": [{ "field": "v4_string", "operator": "not_null" }],
              "actions": [
                {
                  "type": "recommendation",
                  "field": "v4_memo",
                  "title": "Suggest Memo",
                  "message": "Provide memo details for high value account",
                  "actions": [{ "type": "set_value", "field": "v4_memo", "value": "Reviewed" }]
                }
              ]
            }
          ]
        }
        """)!;
        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "validate",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = def });

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var ruleText = result.StructuredContent!.Value.GetProperty("ruleText").GetString()!;
        StringAssert.Contains(ruleText, "\"Suggest Memo\": \"Provide memo details for high value account\"");
    }

    [TestMethod]
    public async Task ManageLogic_BusinessRule_Create_EntityScope_CreatesAddsToSolutionActivatesAndVerifies()
    {
        using var harness = new AuthoringHarness();
        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            solution_name: "devkitv4",
            payload: new JsonObject
            {
                ["definition"] = SampleSimpleRuleJson("DKBR-TEST-CREATE-ENTITY", "entity"),
                ["activate"] = true
            });

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("created_and_activated", root.GetProperty("status").GetString());
        Assert.AreEqual("active", root.GetProperty("state").GetString());
        Assert.IsTrue(root.GetProperty("clientDataCompiled").GetBoolean());
        Assert.AreEqual(2, root.GetProperty("processTriggerCount").GetInt32());
        Assert.AreEqual(harness.ActivationRecordId, root.GetProperty("activationId").GetGuid());
        Assert.IsTrue(root.GetProperty("isAddedToSolution").GetBoolean());

        Assert.HasCount(1, harness.CreatedEntities);
        var created = harness.CreatedEntities[0];
        Assert.AreEqual("workflow", created.LogicalName);
        Assert.AreEqual(2, created.GetAttributeValue<OptionSetValue>("category").Value);
        Assert.AreEqual(1, created.GetAttributeValue<OptionSetValue>("type").Value);
        Assert.AreEqual(2, created.GetAttributeValue<OptionSetValue>("processtriggerscope").Value);
        Assert.IsFalse(created.Contains("clientdata"));
        Assert.IsFalse(created.Contains("processtriggerformid"));
        Assert.HasCount(1, harness.AddedSolutionComponents);
    }

    [TestMethod]
    public async Task ManageLogic_BusinessRule_Create_OneForm_SetsProcessTriggerFormId()
    {
        using var harness = new AuthoringHarness();
        var def = SampleSimpleRuleJson("DKBR-TEST-CREATE-FORM", "form");
        def["form"] = "Account DevKitV4";

        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = def, ["activate"] = false });

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("created_draft", root.GetProperty("status").GetString());
        Assert.AreEqual(TestAccountMetadataProvider.AccountFormId, root.GetProperty("formId").GetGuid());

        var created = harness.CreatedEntities.Single();
        Assert.AreEqual(1, created.GetAttributeValue<OptionSetValue>("processtriggerscope").Value);
        Assert.AreEqual(TestAccountMetadataProvider.AccountFormId, created.GetAttributeValue<Guid>("processtriggerformid"));
        Assert.HasCount(0, harness.StateUpdates);
    }

    [TestMethod]
    public async Task ManageLogic_BusinessRule_Create_DryRun_DoesNotWrite()
    {
        using var harness = new AuthoringHarness(dryRun: true);
        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = SampleSimpleRuleJson("DKBR-TEST-DRY", "entity") });

        Assert.IsFalse(result.IsError == true);
        Assert.AreEqual("not_executed", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.HasCount(0, harness.CreatedEntities);
    }

    [TestMethod]
    public async Task ManageLogic_BusinessRule_Create_ActivationFailure_RollsBackDraft()
    {
        using var harness = new AuthoringHarness { FailActivation = true };
        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = SampleSimpleRuleJson("DKBR-TEST-ROLLBACK", "entity") });

        Assert.IsTrue(result.IsError == true);
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("activation_failed", details.GetProperty("status").GetString());
        Assert.IsTrue(details.GetProperty("rolledBack").GetBoolean());
        Assert.HasCount(1, harness.DeletedIds);
    }

    [TestMethod]
    public async Task ManageLogic_BusinessRule_Update_ActiveRule_BacksUpDeactivatesUpdatesAndReactivates()
    {
        using var harness = new AuthoringHarness { ExistingState = 1, ExistingStatus = 2, ExistingRowVersion = "99" };
        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "update",
            id: harness.ExistingRuleId.ToString("D"),
            payload: new JsonObject
            {
                ["definition"] = SampleSimpleRuleJson("DKBR-TEST-UPDATED", "all_forms"),
                ["expected_version"] = "99"
            });

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("updated_and_activated", root.GetProperty("status").GetString());
        Assert.AreEqual("active", root.GetProperty("state").GetString());
        var backupPath = root.GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
        Assert.IsTrue(File.Exists(backupPath), $"Expected backup file at '{backupPath}'.");

        // Deactivate (state=0) -> Update definition -> Reactivate (state=1)
        Assert.HasCount(2, harness.StateUpdates);
        Assert.AreEqual(0, harness.StateUpdates[0].Target.GetAttributeValue<OptionSetValue>("statecode").Value);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, harness.StateUpdates[0].ConcurrencyBehavior);
        Assert.AreEqual(1, harness.StateUpdates[1].Target.GetAttributeValue<OptionSetValue>("statecode").Value);
        Assert.HasCount(1, harness.UpdatedEntities);
        Assert.AreEqual("DKBR-TEST-UPDATED", harness.UpdatedEntities[0].GetAttributeValue<string>("name"));
    }

    [TestMethod]
    public async Task ManageLogic_BusinessRule_Update_RejectsManagedAndVersionMismatch()
    {
        using var managedHarness = new AuthoringHarness { ExistingIsManaged = true };
        var managedRes = await managedHarness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "update",
            id: managedHarness.ExistingRuleId.ToString("D"),
            payload: new JsonObject { ["definition"] = SampleSimpleRuleJson("X", "entity") });
        Assert.IsTrue(managedRes.IsError == true);
        StringAssert.Contains(managedRes.StructuredContent!.Value.GetProperty("error").GetString(), "managed");

        using var mismatchHarness = new AuthoringHarness { ExistingRowVersion = "100" };
        var mismatchRes = await mismatchHarness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "update",
            id: mismatchHarness.ExistingRuleId.ToString("D"),
            payload: new JsonObject
            {
                ["definition"] = SampleSimpleRuleJson("X", "entity"),
                ["expected_version"] = "50"
            });
        Assert.IsTrue(mismatchRes.IsError == true);
        StringAssert.Contains(mismatchRes.StructuredContent!.Value.GetProperty("error").GetString(), "Concurrency mismatch");
    }

    [TestMethod]
    public async Task ManageLogic_RouterGuards_ValidateFastFailAndPreserveOtherAutomations()
    {
        var tool = new ManageLogicTool(null!);
        var id = Guid.NewGuid().ToString("D");

        var badCases = new[]
        {
            tool.InvokeAsync(resource: "business_rule", action: "create", entity_name: "account", id: id),
            tool.InvokeAsync(resource: "business_rule", action: "validate", entity_name: ""),
            tool.InvokeAsync(resource: "business_rule", action: "update", id: "not-a-guid"),
            tool.InvokeAsync(resource: "business_rule", action: "validate", entity_name: "account", payload: new JsonObject { ["bogus"] = 1 }),
            tool.InvokeAsync(resource: "workflow", action: "create", entity_name: "account"),
            tool.InvokeAsync(resource: "flow", action: "validate", entity_name: "account"),
            tool.InvokeAsync(resource: "bpf", action: "update", id: id)
        };

        foreach (var task in badCases)
        {
            var res = await task;
            Assert.IsTrue(res.IsError == true);
            Assert.DoesNotContain("Connection routing", res.StructuredContent!.Value.GetProperty("error").GetString()!);
        }
    }

    private static JsonObject SampleSimpleRuleJson(string name, string scope) => new()
    {
        ["name"] = name,
        ["scope"] = scope,
        ["branches"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "Check OptionSet",
                ["conditions"] = new JsonArray
                {
                    new JsonObject { ["field"] = "v4_optionset", ["operator"] = "equal", ["value"] = "Category_A" }
                },
                ["actions"] = new JsonArray
                {
                    new JsonObject { ["type"] = "lock", ["field"] = "v4_string" }
                }
            },
            new JsonObject
            {
                ["is_else"] = true,
                ["actions"] = new JsonArray
                {
                    new JsonObject { ["type"] = "unlock", ["field"] = "v4_string" }
                }
            }
        }
    };

    private sealed class AuthoringHarness : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly EntityMetadata _accountMeta = TestAccountMetadataProvider.BuildAccountMetadata();
        private readonly string _tempWorkspace = Path.Combine(Path.GetTempPath(), "devkit-br-tests-" + Guid.NewGuid().ToString("N"));
        private string? _lastCreatedXaml;
        private Guid _lastCreatedId;

        internal ManageLogicTool Tool { get; }
        internal Guid ExistingRuleId { get; } = Guid.Parse("11111111-2222-3333-4444-555555555555");
        internal Guid ActivationRecordId { get; } = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        internal int ExistingState { get; init; } = 0;
        internal int ExistingStatus { get; init; } = 1;
        internal bool ExistingIsManaged { get; init; } = false;
        internal string ExistingRowVersion { get; init; } = "42";
        internal bool FailActivation { get; init; }

        internal List<Entity> CreatedEntities { get; } = [];
        internal List<Entity> UpdatedEntities { get; } = [];
        internal List<UpdateRequest> StateUpdates { get; } = [];
        internal List<Guid> DeletedIds { get; } = [];
        internal List<AddSolutionComponentRequest> AddedSolutionComponents { get; } = [];

        internal AuthoringHarness(bool dryRun = false)
        {
            Directory.CreateDirectory(_tempWorkspace);
            var connection = new ConnectionBundle("sandbox", _fake.Client, dryRun, "https://sandbox.crm.dynamics.com",
                _fake.Client, _fake.Client, null!, null!, null!);
            Tool = new ManageLogicTool(new SingleConnectionResolver(connection));

            _fake.OnExecute = request =>
            {
                if (request is RetrieveEntityRequest re)
                {
                    if (re.LogicalName.Equals("account", StringComparison.OrdinalIgnoreCase))
                    {
                        var resp = new RetrieveEntityResponse();
                        resp.Results["EntityMetadata"] = _accountMeta;
                        return resp;
                    }
                    throw new InvalidOperationException($"Unknown entity '{re.LogicalName}'.");
                }
                if (request is RetrieveAllEntitiesRequest)
                {
                    var resp = new RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[] { _accountMeta };
                    return resp;
                }
                if (request is AddSolutionComponentRequest addSol)
                {
                    AddedSolutionComponents.Add(addSol);
                    return new AddSolutionComponentResponse();
                }
                if (request is UpdateRequest upd && upd.Target.LogicalName == "workflow")
                {
                    StateUpdates.Add(upd);
                    var targetState = upd.Target.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                    if (FailActivation && targetState == 1)
                        throw new InvalidOperationException("You can't create this rule because it contains a cyclical reference.");
                    return new UpdateResponse();
                }
                throw new NotSupportedException($"Unhandled request {request.GetType().Name}");
            };

            _fake.OnCreate = entity =>
            {
                CreatedEntities.Add(entity);
                _lastCreatedId = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
                _lastCreatedXaml = entity.GetAttributeValue<string>("xaml");
                return _lastCreatedId;
            };

            _fake.OnUpdate = entity => UpdatedEntities.Add(entity);

            _fake.OnDelete = (entityName, id) => DeletedIds.Add(id);

            _fake.OnRetrieve = (entityName, id, cols) =>
            {
                if (entityName == "workflow")
                {
                    var activeId = id == _lastCreatedId ? _lastCreatedId : ExistingRuleId;
                    return new Entity("workflow", activeId)
                    {
                        RowVersion = ExistingRowVersion,
                        ["name"] = "Existing Rule",
                        ["category"] = new OptionSetValue(2),
                        ["type"] = new OptionSetValue(1),
                        ["ismanaged"] = ExistingIsManaged,
                        ["primaryentity"] = "account",
                        ["statecode"] = new OptionSetValue(ExistingState),
                        ["statuscode"] = new OptionSetValue(ExistingStatus),
                        ["processtriggerscope"] = new OptionSetValue(2),
                        ["xaml"] = _lastCreatedXaml ?? "",
                        ["clientdata"] = $"<clientdata><clientcode><![CDATA[function pbl_{activeId:N}(eventContext){{}}]]></clientcode></clientdata>"
                    };
                }
                if (entityName == "publisher")
                {
                    return new Entity("publisher", id)
                    {
                        ["customizationprefix"] = "devkit",
                        ["customizationoptionvalueprefix"] = 10000
                    };
                }
                throw new InvalidOperationException($"Unexpected Retrieve({entityName}, {id})");
            };

            _fake.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe)
                {
                    if (qe.EntityName == "systemform")
                    {
                        return new EntityCollection([
                            new Entity("systemform", TestAccountMetadataProvider.AccountFormId)
                            {
                                ["name"] = "Account DevKitV4",
                                ["type"] = new OptionSetValue(2),
                                ["objecttypecode"] = "account",
                                ["formxml"] = "<form><control datafieldname=\"v4_optionset\" /><control datafieldname=\"v4_string\" /></form>"
                            }
                        ]);
                    }
                    if (qe.EntityName == "solution")
                    {
                        return new EntityCollection([
                            new Entity("solution", Guid.NewGuid())
                            {
                                ["uniquename"] = "devkitv4",
                                ["friendlyname"] = "devkitv4",
                                ["ismanaged"] = false,
                                ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
                            }
                        ]);
                    }
                    if (qe.EntityName == "processtrigger")
                    {
                        return new EntityCollection([
                            new Entity("processtrigger", Guid.NewGuid()),
                            new Entity("processtrigger", Guid.NewGuid())
                        ]);
                    }
                    if (qe.EntityName == "workflow")
                    {
                        var isActivationQuery = qe.Criteria.Conditions.Any(c => c.AttributeName == "parentworkflowid");
                        if (isActivationQuery)
                            return new EntityCollection([new Entity("workflow", ActivationRecordId)]);
                        return new EntityCollection();
                    }
                }
                return new EntityCollection();
            };
        }

        public void Dispose()
        {
            _fake.Dispose();
            try { if (Directory.Exists(_tempWorkspace)) Directory.Delete(_tempWorkspace, true); } catch { }
        }
    }

    private sealed class SingleConnectionResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
