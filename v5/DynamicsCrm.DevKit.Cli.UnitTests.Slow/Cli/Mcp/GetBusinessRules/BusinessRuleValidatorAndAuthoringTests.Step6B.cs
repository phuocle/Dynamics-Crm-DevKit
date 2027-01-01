#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetBusinessRules;

[TestClass]
public sealed class BusinessRuleValidatorAndAuthoringTestsStep6B
{
    // ── L357.1: Nested IF validation ────────────────────────────────────────

    [TestMethod]
    [DataRow("branches", "$.branches[0].branches[0]")]
    [DataRow("nested_branches", "$.branches[0].nested_branches[0]")]
    [DataRow("children", "$.branches[0].children[0]")]
    public async Task Step6B_L357_1_NestedIfBranchArray_BlocksWithExactNodePath_AndZeroWrites(string nestedKey, string expectedPath)
    {
        using var harness = new Step6BAuthoringHarness();
        var definition = new JsonObject
        {
            ["name"] = "Step6B Nested IF Rule",
            ["scope"] = "entity",
            ["branches"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "Outer IF",
                    ["conditions"] = new JsonArray
                    {
                        new JsonObject { ["field"] = "v4_optionset", ["operator"] = "equal", ["value"] = "Category_A" }
                    },
                    ["actions"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "lock", ["field"] = "v4_string" }
                    },
                    [nestedKey] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["name"] = "Inner IF",
                            ["conditions"] = new JsonArray
                            {
                                new JsonObject { ["field"] = "creditonhold", ["operator"] = "equal", ["value"] = true }
                            },
                            ["actions"] = new JsonArray
                            {
                                new JsonObject { ["type"] = "set_required", ["field"] = "v4_memo" }
                            }
                        }
                    }
                }
            }
        };

        var createResult = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = definition.DeepClone(), ["activate"] = true });

        Assert.IsTrue(createResult.IsError == true);
        var errors = ExtractErrors(createResult.StructuredContent!.Value);
        var nestedErr = errors.Single(e => e.Code == "NESTED_BRANCH_NOT_SUPPORTED");
        Assert.AreEqual(expectedPath, nestedErr.Path);
        Assert.IsFalse(errors.Any(e => e.Code == "UNKNOWN_PROPERTY"), "Nested branch key should report semantic error, not UNKNOWN_PROPERTY.");
        AssertZeroWrites(harness);

        var updateResult = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "update",
            id: harness.ExistingRuleId.ToString("D"),
            payload: new JsonObject { ["definition"] = definition.DeepClone() });

        Assert.IsTrue(updateResult.IsError == true);
        AssertZeroWrites(harness);
    }

    [TestMethod]
    public async Task Step6B_L357_1_NestedElseBranchObject_AndNestedActionIf_BlocksAtExactPath_AndZeroWrites()
    {
        using var harness = new Step6BAuthoringHarness();
        var definition = JsonNode.Parse("""
        {
          "name": "Step6B Nested Else And Action IF",
          "scope": "all_forms",
          "branches": [
            {
              "name": "Outer IF",
              "conditions": [
                { "field": "v4_optionset", "operator": "equal", "value": "Category_A" }
              ],
              "actions": [
                { "type": "lock", "field": "v4_string" },
                {
                  "type": "if",
                  "conditions": [
                    { "field": "creditonhold", "operator": "equal", "value": true }
                  ],
                  "actions": [
                    { "type": "set_required", "field": "v4_memo" }
                  ]
                }
              ],
              "else_branch": {
                "actions": [
                  { "type": "unlock", "field": "v4_string" }
                ]
              }
            }
          ]
        }
        """)!;

        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = definition, ["activate"] = true });

        Assert.IsTrue(result.IsError == true);
        var errors = ExtractErrors(result.StructuredContent!.Value);
        var nestedPaths = errors.Where(e => e.Code == "NESTED_BRANCH_NOT_SUPPORTED").Select(e => e.Path).ToHashSet();
        Assert.Contains("$.branches[0].else_branch", nestedPaths);
        Assert.Contains("$.branches[0].actions[1]", nestedPaths);
        Assert.IsFalse(errors.Any(e => e.Code == "INVALID_ACTION_TYPE"));
        AssertZeroWrites(harness);
    }

    // ── L357.2 [B]: BPF Stage Conditions (Write-Blocked Across All Scopes) ──

    [TestMethod]
    [DataRow("entity", null)]
    [DataRow("all_forms", null)]
    [DataRow("form", "Account DevKitV4")]
    public async Task Step6B_L357_2_BpfStageCondition_StageS1_BlockedAcrossAllScopes_WithZeroWrites(string scope, string? form)
    {
        using var harness = new Step6BAuthoringHarness();
        var definition = new JsonObject
        {
            ["name"] = $"Step6B Stage S1 ({scope})",
            ["scope"] = scope,
            ["branches"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "Check BPF Stage S1 + Credit Hold",
                    ["conditions"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["stage"] = "S1",
                            ["bpf"] = "Opportunity Sales Process"
                        },
                        new JsonObject
                        {
                            ["field"] = "creditonhold",
                            ["operator"] = "equal",
                            ["value"] = true
                        }
                    },
                    ["actions"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "lock", ["field"] = "v4_string" }
                    }
                }
            }
        };
        if (form != null)
            definition["form"] = form;

        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = definition, ["activate"] = true });

        Assert.IsTrue(result.IsError == true);
        var errors = ExtractErrors(result.StructuredContent!.Value);
        var err = errors.Single(e => e.Code == "unsupported_bpf_stage_condition");
        Assert.AreEqual("$.branches[0].conditions[0]", err.Path);
        StringAssert.Contains(err.Message, "stage=S1");
        StringAssert.Contains(err.Suggestion, "BPF Designer");
        Assert.IsFalse(errors.Any(e => e.Code is "MISSING_FIELD" or "INVALID_OPERATOR" or "UNKNOWN_PROPERTY"));
        AssertZeroWrites(harness);
    }

    [TestMethod]
    [DataRow("stageid")]
    [DataRow("processid")]
    [DataRow("activestageid")]
    [DataRow("traversedpath")]
    [DataRow("processstage.stagename")]
    [DataRow("bpf.stage")]
    public async Task Step6B_L357_2_BpfStageFields_BlockedWithExactPath_AndZeroWrites(string fieldName)
    {
        using var harness = new Step6BAuthoringHarness();
        var definition = new JsonObject
        {
            ["name"] = $"Step6B BPF Field {fieldName}",
            ["scope"] = "all_forms",
            ["branches"] = new JsonArray
            {
                new JsonObject
                {
                    ["conditions"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["field"] = fieldName,
                            ["operator"] = "equal",
                            ["value"] = "S1"
                        }
                    },
                    ["actions"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "lock", ["field"] = "v4_string" }
                    }
                }
            }
        };

        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = definition, ["activate"] = true });

        Assert.IsTrue(result.IsError == true);
        var errors = ExtractErrors(result.StructuredContent!.Value);
        var err = errors.Single(e => e.Code == "unsupported_bpf_stage_condition");
        Assert.AreEqual("$.branches[0].conditions[0].field", err.Path);
        StringAssert.Contains(err.Suggestion, "BPF Designer");
        AssertZeroWrites(harness);
    }

    [TestMethod]
    public async Task Step6B_L357_2_BpfStageOnRootAndBranch_BlockedWithExactPath_AndZeroWrites()
    {
        using var harness = new Step6BAuthoringHarness();
        var definition = JsonNode.Parse("""
        {
          "name": "Step6B Root And Branch Stage",
          "scope": "entity",
          "bpf_stage": "S1",
          "branches": [
            {
              "stage": "S1",
              "conditions": [
                { "field": "v4_string", "operator": "not_null" }
              ],
              "actions": [
                { "type": "lock", "field": "v4_string" }
              ]
            }
          ]
        }
        """)!;

        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = definition, ["activate"] = true });

        Assert.IsTrue(result.IsError == true);
        var errors = ExtractErrors(result.StructuredContent!.Value);
        var paths = errors.Where(e => e.Code == "unsupported_bpf_stage_condition").Select(e => e.Path).ToHashSet();
        Assert.Contains("$.bpf_stage", paths);
        Assert.Contains("$.branches[0].stage", paths);
        AssertZeroWrites(harness);
    }

    // ── L357.2 [B]: Related Entity Conditions (Write-Blocked Across All Scopes)

    [TestMethod]
    [DataRow("entity", null)]
    [DataRow("all_forms", null)]
    [DataRow("form", "Account DevKitV4")]
    public async Task Step6B_L357_2_RelatedEntityProperties_BlockedAcrossAllScopes_WithGuidance_AndZeroWrites(string scope, string? form)
    {
        using var harness = new Step6BAuthoringHarness();
        var definition = new JsonObject
        {
            ["name"] = $"Step6B Related Entity Prop ({scope})",
            ["scope"] = scope,
            ["branches"] = new JsonArray
            {
                new JsonObject
                {
                    ["conditions"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["related_entity"] = "contact",
                            ["lookup_path"] = "primarycontactid.emailaddress1",
                            ["field"] = "name",
                            ["operator"] = "not_null"
                        }
                    },
                    ["actions"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "lock", ["field"] = "v4_string" }
                    }
                }
            }
        };
        if (form != null)
            definition["form"] = form;

        var result = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = definition, ["activate"] = true });

        Assert.IsTrue(result.IsError == true);
        var errors = ExtractErrors(result.StructuredContent!.Value);
        var err = errors.Single(e => e.Code == "unsupported_related_entity_condition");
        Assert.AreEqual("$.branches[0].conditions[0]", err.Path);
        StringAssert.Contains(err.Suggestion, "Formula/Calculated column");
        StringAssert.Contains(err.Suggestion, "JavaScript");
        StringAssert.Contains(err.Suggestion, "Plug-in");
        AssertZeroWrites(harness);
    }

    [TestMethod]
    public async Task Step6B_L357_2_RelatedEntityDotPaths_AndWrongLookupTarget_BlockedWithExactPath_AndZeroWrites()
    {
        using var harness = new Step6BAuthoringHarness();
        var dotPathDef = JsonNode.Parse("""
        {
          "name": "Step6B Related Dot Paths",
          "scope": "all_forms",
          "branches": [
            {
              "conditions": [
                { "field": "parentcustomerid.name", "operator": "equal", "value": "Contoso" },
                { "field": "v4_money", "operator": "greater_than", "compare_field": "account.revenue" }
              ],
              "actions": [
                {
                  "type": "set_value",
                  "field": "v4_money",
                  "formula": { "field": "v4_money", "op": "add", "value_field": "parentcustomerid.creditlimit" }
                }
              ]
            }
          ]
        }
        """)!;

        var dotRes = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = dotPathDef, ["activate"] = true });

        Assert.IsTrue(dotRes.IsError == true);
        var dotErrors = ExtractErrors(dotRes.StructuredContent!.Value);
        var dotPaths = dotErrors.Where(e => e.Code == "RELATED_FIELD_NOT_SUPPORTED").Select(e => e.Path).ToHashSet();
        Assert.Contains("$.branches[0].conditions[0].field", dotPaths);
        Assert.Contains("$.branches[0].conditions[1].compare_field", dotPaths);
        Assert.Contains("$.branches[0].actions[0].formula.value_field", dotPaths);
        StringAssert.Contains(dotErrors[0].Suggestion, "JavaScript");
        StringAssert.Contains(dotErrors[0].Suggestion, "Plug-in");
        AssertZeroWrites(harness);

        // Wrong lookup target table (v4_lookup only allows 'contact', not 'account')
        var wrongLookupDef = JsonNode.Parse("""
        {
          "name": "Step6B Wrong Lookup Target",
          "scope": "entity",
          "branches": [
            {
              "conditions": [
                {
                  "field": "v4_lookup",
                  "operator": "equal",
                  "lookup": {
                    "entity": "account",
                    "id": "11111111-1111-1111-1111-111111111111",
                    "name": "Wrong Table"
                  }
                }
              ],
              "actions": [
                { "type": "lock", "field": "v4_string" }
              ]
            }
          ]
        }
        """)!;

        var lookupRes = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = wrongLookupDef, ["activate"] = true });

        Assert.IsTrue(lookupRes.IsError == true);
        var lookupErrors = ExtractErrors(lookupRes.StructuredContent!.Value);
        var lookupErr = lookupErrors.Single(e => e.Code == "INVALID_LOOKUP_TARGET");
        Assert.AreEqual("$.branches[0].conditions[0].lookup.entity", lookupErr.Path);
        AssertZeroWrites(harness);
    }

    // ── Regression: Flat IF / ELSE IF / ELSE and Dry-Run ────────────────────

    [TestMethod]
    public async Task Step6B_Regression_FlatIfElseIfElse_ValidateAndDryRun_StillSucceed()
    {
        using var harness = new Step6BAuthoringHarness(dryRun: true);
        var flatRule = JsonNode.Parse("""
        {
          "name": "Step6B Flat IF ELSE IF ELSE",
          "scope": "all_forms",
          "branches": [
            {
              "name": "Category A",
              "conditions": [
                { "field": "v4_optionset", "operator": "equal", "value": "Category_A" }
              ],
              "actions": [
                { "type": "lock", "field": "v4_string" }
              ]
            },
            {
              "name": "Category B",
              "conditions": [
                { "field": "v4_optionset", "operator": "equal", "value": "Category_B" }
              ],
              "actions": [
                { "type": "set_required", "field": "v4_memo" }
              ]
            },
            {
              "name": "Default",
              "is_else": true,
              "actions": [
                { "type": "unlock", "field": "v4_string" }
              ]
            }
          ]
        }
        """)!;

        var validateRes = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "validate",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = flatRule.DeepClone() });

        Assert.IsFalse(validateRes.IsError == true, validateRes.StructuredContent?.GetRawText());
        Assert.IsTrue(validateRes.StructuredContent!.Value.GetProperty("valid").GetBoolean());
        Assert.AreEqual("complete", validateRes.StructuredContent!.Value.GetProperty("xamlParseStatus").GetString());

        var dryRunRes = await harness.Tool.InvokeAsync(
            resource: "business_rule",
            action: "create",
            entity_name: "account",
            payload: new JsonObject { ["definition"] = flatRule.DeepClone(), ["activate"] = true });

        Assert.IsFalse(dryRunRes.IsError == true, dryRunRes.StructuredContent?.GetRawText());
        Assert.AreEqual("not_executed", dryRunRes.StructuredContent!.Value.GetProperty("status").GetString());
        AssertZeroWrites(harness);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private sealed record ErrorEntry(string Code, string Path, string Message, string? Suggestion);

    private static List<ErrorEntry> ExtractErrors(JsonElement structured)
    {
        var details = structured.GetProperty("details");
        var list = new List<ErrorEntry>();
        foreach (var item in details.GetProperty("errors").EnumerateArray())
        {
            var code = ReadJsonString(item, "Code", "code") ?? "";
            var path = ReadJsonString(item, "Path", "path") ?? "";
            var message = ReadJsonString(item, "Message", "message") ?? "";
            var suggestion = ReadJsonString(item, "Suggestion", "suggestion");
            list.Add(new ErrorEntry(code, path, message, suggestion));
        }
        return list;
    }

    private static string? ReadJsonString(JsonElement obj, string primary, string fallback)
    {
        if (obj.TryGetProperty(primary, out var p) && p.ValueKind == JsonValueKind.String)
            return p.GetString();
        if (obj.TryGetProperty(fallback, out var f) && f.ValueKind == JsonValueKind.String)
            return f.GetString();
        return null;
    }

    private static void AssertZeroWrites(Step6BAuthoringHarness harness)
    {
        Assert.HasCount(0, harness.CreatedEntities, "Expected 0 Create requests.");
        Assert.HasCount(0, harness.UpdatedEntities, "Expected 0 Update requests.");
        Assert.HasCount(0, harness.StateUpdates, "Expected 0 workflow state UpdateRequest calls.");
        Assert.HasCount(0, harness.DeletedIds, "Expected 0 Delete requests.");
    }

    private sealed class Step6BAuthoringHarness : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly EntityMetadata _accountMeta = TestAccountMetadataProvider.BuildAccountMetadata();

        internal ManageLogicTool Tool { get; }
        internal Guid ExistingRuleId { get; } = Guid.Parse("22222222-3333-4444-5555-666666666666");
        internal List<Entity> CreatedEntities { get; } = [];
        internal List<Entity> UpdatedEntities { get; } = [];
        internal List<UpdateRequest> StateUpdates { get; } = [];
        internal List<Guid> DeletedIds { get; } = [];

        internal Step6BAuthoringHarness(bool dryRun = false)
        {
            var connection = new ConnectionBundle("sandbox", _fake.Client, dryRun, "https://sandbox.crm.dynamics.com",
                _fake.Client, _fake.Client, null!, null!, null!);
            Tool = new ManageLogicTool(new SingleConnectionResolver(connection));

            _fake.OnExecute = request =>
            {
                if (request is RetrieveEntityRequest re && re.LogicalName.Equals("account", StringComparison.OrdinalIgnoreCase))
                {
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = _accountMeta;
                    return resp;
                }
                if (request is RetrieveAllEntitiesRequest)
                {
                    var resp = new RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[] { _accountMeta };
                    return resp;
                }
                if (request is UpdateRequest upd && upd.Target.LogicalName == "workflow")
                {
                    StateUpdates.Add(upd);
                    return new UpdateResponse();
                }
                throw new NotSupportedException($"Unhandled request {request.GetType().Name}");
            };

            _fake.OnCreate = entity =>
            {
                CreatedEntities.Add(entity);
                return entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
            };

            _fake.OnUpdate = entity => UpdatedEntities.Add(entity);
            _fake.OnDelete = (_, id) => DeletedIds.Add(id);

            _fake.OnRetrieve = (entityName, id, _) =>
            {
                if (entityName == "workflow")
                {
                    return new Entity("workflow", id)
                    {
                        RowVersion = "10",
                        ["name"] = "Existing Draft Rule",
                        ["category"] = new OptionSetValue(2),
                        ["type"] = new OptionSetValue(1),
                        ["ismanaged"] = false,
                        ["primaryentity"] = "account",
                        ["statecode"] = new OptionSetValue(0),
                        ["statuscode"] = new OptionSetValue(1),
                        ["processtriggerscope"] = new OptionSetValue(2),
                        ["xaml"] = ""
                    };
                }
                throw new InvalidOperationException($"Unexpected Retrieve({entityName}, {id})");
            };

            _fake.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe && qe.EntityName == "systemform")
                {
                    return new EntityCollection([
                        new Entity("systemform", TestAccountMetadataProvider.AccountFormId)
                        {
                            ["name"] = "Account DevKitV4",
                            ["type"] = new OptionSetValue(2),
                            ["objecttypecode"] = "account",
                            ["formxml"] = "<form><control datafieldname=\"v4_optionset\" /><control datafieldname=\"v4_string\" /><control datafieldname=\"creditonhold\" /></form>"
                        }
                    ]);
                }
                return new EntityCollection();
            };
        }

        public void Dispose() => _fake.Dispose();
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
