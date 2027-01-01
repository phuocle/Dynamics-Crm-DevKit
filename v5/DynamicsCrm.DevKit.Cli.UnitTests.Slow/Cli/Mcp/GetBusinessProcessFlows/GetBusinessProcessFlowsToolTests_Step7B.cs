#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetBusinessProcessFlows;

[TestClass]
public sealed class GetBusinessProcessFlowsToolTests_Step7B
{
    private static readonly Guid BpfId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    private static readonly Guid Stage1Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Stage2Id = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Stage3Id = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid RoleSalesId = Guid.Parse("99999999-1111-1111-1111-111111111111");
    private static readonly Guid RoleAdminId = Guid.Parse("99999999-2222-2222-2222-222222222222");

    private static string BuildTwoBranchClientData() => $@"{{
  ""__class"": ""EntityStep:Microsoft.Crm.Workflow.ObjectModel"",
  ""steps"": {{
    ""list"": [
      {{
        ""__class"": ""StageStep:Microsoft.Crm.Workflow.ObjectModel"",
        ""stageId"": ""{Stage1Id:D}"",
        ""description"": ""S1 Qualify"",
        ""entityName"": ""opportunity"",
        ""stageCategory"": 0,
        ""steps"": {{
          ""list"": [
            {{
              ""__class"": ""StepStep:Microsoft.Crm.Workflow.ObjectModel"",
              ""stepId"": ""step-s1-est"",
              ""description"": ""Est. Revenue"",
              ""isProcessRequired"": true,
              ""steps"": {{
                ""list"": [
                  {{
                    ""__class"": ""ControlStep:Microsoft.Crm.Workflow.ObjectModel"",
                    ""controlId"": ""ctrl_estimatedvalue"",
                    ""dataFieldName"": ""estimatedvalue"",
                    ""controlDisplayName"": ""Est. Revenue""
                  }}
                ]
              }}
            }},
            {{
              ""__class"": ""StepStep:Microsoft.Crm.Workflow.ObjectModel"",
              ""stepId"": ""step-s1-topic"",
              ""description"": ""Topic"",
              ""isProcessRequired"": false,
              ""steps"": {{
                ""list"": [
                  {{
                    ""__class"": ""ControlStep:Microsoft.Crm.Workflow.ObjectModel"",
                    ""controlId"": ""ctrl_name"",
                    ""dataFieldName"": ""name"",
                    ""controlDisplayName"": ""Topic""
                  }}
                ]
              }}
            }}
          ]
        }}
      }},
      {{
        ""__class"": ""ConditionStep:Microsoft.Crm.Workflow.ObjectModel"",
        ""description"": ""High Value Branch"",
        ""conditionExpression"": {{
          ""attributeName"": ""estimatedvalue"",
          ""conditionOperator"": ""GreaterEqual"",
          ""value"": 100000
        }},
        ""thenSteps"": {{
          ""list"": [
            {{
              ""__class"": ""StageStep:Microsoft.Crm.Workflow.ObjectModel"",
              ""stageId"": ""{Stage2Id:D}"",
              ""description"": ""S2 Enterprise Review"",
              ""entityName"": ""opportunity"",
              ""stageCategory"": 7,
              ""steps"": {{
                ""list"": [
                  {{
                    ""__class"": ""StepStep:Microsoft.Crm.Workflow.ObjectModel"",
                    ""stepId"": ""step-s2-vp"",
                    ""description"": ""VP Approval"",
                    ""isProcessRequired"": true,
                    ""steps"": {{
                      ""list"": [
                        {{
                          ""__class"": ""ControlStep:Microsoft.Crm.Workflow.ObjectModel"",
                          ""controlId"": ""ctrl_vpapproval"",
                          ""dataFieldName"": ""new_vpapproval"",
                          ""controlDisplayName"": ""VP Approval""
                        }}
                      ]
                    }}
                  }}
                ]
              }}
            }}
          ]
        }},
        ""elseSteps"": {{
          ""list"": [
            {{
              ""__class"": ""ConditionStep:Microsoft.Crm.Workflow.ObjectModel"",
              ""description"": ""Standard Branch"",
              ""conditionExpression"": {{
                ""attributeName"": ""estimatedvalue"",
                ""conditionOperator"": ""LessThan"",
                ""value"": 100000
              }},
              ""thenSteps"": {{
                ""list"": [
                  {{
                    ""__class"": ""StageStep:Microsoft.Crm.Workflow.ObjectModel"",
                    ""stageId"": ""{Stage3Id:D}"",
                    ""description"": ""S3 Standard Close"",
                    ""entityName"": ""opportunity"",
                    ""stageCategory"": 3,
                    ""steps"": {{
                      ""list"": [
                        {{
                          ""__class"": ""StepStep:Microsoft.Crm.Workflow.ObjectModel"",
                          ""stepId"": ""step-s3-check"",
                          ""description"": ""Standard Check"",
                          ""isProcessRequired"": false,
                          ""steps"": {{
                            ""list"": [
                              {{
                                ""__class"": ""ControlStep:Microsoft.Crm.Workflow.ObjectModel"",
                                ""controlId"": ""ctrl_stdcheck"",
                                ""dataFieldName"": ""new_standardcheck"",
                                ""controlDisplayName"": ""Standard Check""
                              }}
                            ]
                          }}
                        }}
                      ]
                    }}
                  }}
                ]
              }}
            }}
          ]
        }}
      }}
    ]
  }}
}}";

    private static Entity CreateBpfWorkflowEntity(string? clientData, int stateCode = 1) => new("workflow", BpfId)
    {
        ["workflowid"] = BpfId,
        ["name"] = "Enterprise Sales Process",
        ["uniquename"] = "new_enterprisesalesprocess",
        ["primaryentity"] = "opportunity",
        ["statecode"] = new OptionSetValue(stateCode),
        ["statuscode"] = new OptionSetValue(stateCode == 1 ? 2 : 1),
        ["businessprocesstype"] = new OptionSetValue(0),
        ["ismanaged"] = false,
        ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) { Name = "Dev User" },
        ["clientdata"] = clientData
    };

    private static List<Entity> CreateThreeProcessStages() =>
    [
        new("processstage", Stage1Id)
        {
            ["processstageid"] = Stage1Id,
            ["stagename"] = "S1 Qualify",
            ["stagecategory"] = new OptionSetValue(0),
            ["primaryentitytypecode"] = "opportunity"
        },
        new("processstage", Stage2Id)
        {
            ["processstageid"] = Stage2Id,
            ["stagename"] = "S2 Enterprise Review",
            ["stagecategory"] = new OptionSetValue(7),
            ["primaryentitytypecode"] = "opportunity"
        },
        new("processstage", Stage3Id)
        {
            ["processstageid"] = Stage3Id,
            ["stagename"] = "S3 Standard Close",
            ["stagecategory"] = new OptionSetValue(3),
            ["primaryentitytypecode"] = "opportunity"
        }
    ];

    private static List<Entity> CreateSecurityRoleRows(string uniqueName) =>
    [
        new("role", RoleSalesId)
        {
            ["roleid"] = RoleSalesId,
            ["name"] = "Salesperson",
            ["businessunitid"] = new EntityReference("businessunit", Guid.NewGuid()) { Name = "Root BU" },
            ["ismanaged"] = false,
            ["p.name"] = new AliasedValue("privilege", "name", $"prvRead{uniqueName}")
        },
        new("role", RoleSalesId)
        {
            ["roleid"] = RoleSalesId,
            ["name"] = "Salesperson",
            ["businessunitid"] = new EntityReference("businessunit", Guid.NewGuid()) { Name = "Root BU" },
            ["ismanaged"] = false,
            ["p.name"] = new AliasedValue("privilege", "name", $"prvWrite{uniqueName}")
        },
        new("role", RoleAdminId)
        {
            ["roleid"] = RoleAdminId,
            ["name"] = "System Administrator",
            ["businessunitid"] = new EntityReference("businessunit", Guid.NewGuid()) { Name = "Root BU" },
            ["ismanaged"] = true,
            ["p.name"] = new AliasedValue("privilege", "name", $"prvCreate{uniqueName}")
        }
    ];

    private static ConnectionBundle CreateBundle(IOrganizationService orgService) =>
        new("test-env", null, false, null, orgService, null, null, null, null);

    // ─────────────────────────────────────────────────────────────────────────
    // L387.2 — inspect_automation(resource='bpfs'): steps, branches, securityRoles
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void L387_2_InspectBpfDetail_TwoBranches_ReturnsConditionsStepsAndSecurityRoles_ZeroWrites()
    {
        var clientData = BuildTwoBranchClientData();
        var org = new RecordingFakeOrgService(fetchXml =>
        {
            if (fetchXml.Contains("<entity name='workflow'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection([CreateBpfWorkflowEntity(clientData)]);
            if (fetchXml.Contains("<entity name='processstage'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection(CreateThreeProcessStages());
            if (fetchXml.Contains("<entity name='role'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection(CreateSecurityRoleRows("new_enterprisesalesprocess"));
            return new EntityCollection();
        });

        var tool = new GetBusinessProcessFlowsTool(org);
        var result = tool.get_business_process_flows(bpf_id: BpfId.ToString("D"));

        Assert.IsFalse(result.IsError ?? false, result.GetText());
        Assert.AreEqual(0, org.WriteCount, "Inspecting BPF detail must perform 0 writes.");

        var root = result.StructuredContent!.Value;
        Assert.AreEqual("detail", root.GetProperty("mode").GetString());
        var bpf = root.GetProperty("bpf");
        Assert.AreEqual(3, bpf.GetProperty("stageCount").GetInt32());

        var stages = bpf.GetProperty("stages").EnumerateArray().ToList();
        Assert.AreEqual(3, stages.Count);

        // S1: 2 steps + 2 branches (to S2 and S3)
        var s1 = stages[0];
        Assert.AreEqual(Stage1Id.ToString("D"), s1.GetProperty("stageId").GetString());
        var s1Steps = s1.GetProperty("steps").EnumerateArray().ToList();
        Assert.AreEqual(2, s1Steps.Count);
        Assert.AreEqual("estimatedvalue", s1Steps[0].GetProperty("attributeName").GetString());
        Assert.IsTrue(s1Steps[0].GetProperty("isRequired").GetBoolean());
        Assert.AreEqual("name", s1Steps[1].GetProperty("attributeName").GetString());
        Assert.IsFalse(s1Steps[1].GetProperty("isRequired").GetBoolean());

        var s1Branches = s1.GetProperty("branches").EnumerateArray().ToList();
        Assert.AreEqual(2, s1Branches.Count);
        Assert.AreEqual("estimatedvalue >= 100000", s1Branches[0].GetProperty("condition").GetString());
        Assert.AreEqual(Stage2Id.ToString("D"), s1Branches[0].GetProperty("targetStageId").GetString());
        Assert.AreEqual("S2 Enterprise Review", s1Branches[0].GetProperty("targetStageName").GetString());
        Assert.AreEqual("High Value Branch", s1Branches[0].GetProperty("branchLabel").GetString());

        Assert.AreEqual("estimatedvalue < 100000", s1Branches[1].GetProperty("condition").GetString());
        Assert.AreEqual(Stage3Id.ToString("D"), s1Branches[1].GetProperty("targetStageId").GetString());
        Assert.AreEqual("S3 Standard Close", s1Branches[1].GetProperty("targetStageName").GetString());
        Assert.AreEqual("Standard Branch", s1Branches[1].GetProperty("branchLabel").GetString());

        // S2 steps
        var s2Steps = stages[1].GetProperty("steps").EnumerateArray().ToList();
        Assert.AreEqual(1, s2Steps.Count);
        Assert.AreEqual("new_vpapproval", s2Steps[0].GetProperty("attributeName").GetString());
        Assert.IsTrue(s2Steps[0].GetProperty("isRequired").GetBoolean());

        // S3 steps
        var s3Steps = stages[2].GetProperty("steps").EnumerateArray().ToList();
        Assert.AreEqual(1, s3Steps.Count);
        Assert.AreEqual("new_standardcheck", s3Steps[0].GetProperty("attributeName").GetString());
        Assert.IsFalse(s3Steps[0].GetProperty("isRequired").GetBoolean());

        // Security roles separated cleanly from stages
        var roles = bpf.GetProperty("securityRoles").EnumerateArray().ToList();
        Assert.AreEqual(2, roles.Count);
        Assert.AreEqual("Salesperson", roles[0].GetProperty("name").GetString());
        var salesPrivs = roles[0].GetProperty("privileges").EnumerateArray().Select(x => x.GetString()).ToList();
        CollectionAssert.AreEquivalent(new[] { "Read", "Write" }, salesPrivs);
        Assert.AreEqual("System Administrator", roles[1].GetProperty("name").GetString());
    }

    [TestMethod]
    public void L387_2_InspectBpfList_IncludeStagesTrue_IncludesStepsBranchesAndSecurityRoles_ZeroWrites()
    {
        var clientData = BuildTwoBranchClientData();
        var org = new RecordingFakeOrgService(fetchXml =>
        {
            if (fetchXml.Contains("<entity name='workflow'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection([CreateBpfWorkflowEntity(clientData)]);
            if (fetchXml.Contains("aggregate='true'", StringComparison.OrdinalIgnoreCase))
            {
                var agg = new Entity("processstage")
                {
                    ["processId"] = new AliasedValue("processstage", "processid", new EntityReference("workflow", BpfId)),
                    ["stageCount"] = new AliasedValue("processstage", "processstageid", 3)
                };
                return new EntityCollection([agg]);
            }
            if (fetchXml.Contains("<entity name='processstage'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection(CreateThreeProcessStages());
            if (fetchXml.Contains("<entity name='role'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection(CreateSecurityRoleRows("new_enterprisesalesprocess"));
            return new EntityCollection();
        });

        var tool = new GetBusinessProcessFlowsTool(org);
        var result = tool.get_business_process_flows(include_stages: true);

        Assert.IsFalse(result.IsError ?? false, result.GetText());
        Assert.AreEqual(0, org.WriteCount);

        var root = result.StructuredContent!.Value;
        Assert.AreEqual("list", root.GetProperty("mode").GetString());
        var bpf = root.GetProperty("bpfs").EnumerateArray().First();
        Assert.AreEqual(3, bpf.GetProperty("stages").GetArrayLength());
        Assert.AreEqual(2, bpf.GetProperty("stages")[0].GetProperty("branches").GetArrayLength());
        Assert.AreEqual(2, bpf.GetProperty("securityRoles").GetArrayLength());
    }

    [TestMethod]
    public void L387_2_InspectBpfDetail_RoleQueryPermissionDenied_ReturnsStagesGracefully_ZeroWrites()
    {
        var clientData = BuildTwoBranchClientData();
        var org = new RecordingFakeOrgService(fetchXml =>
        {
            if (fetchXml.Contains("<entity name='workflow'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection([CreateBpfWorkflowEntity(clientData)]);
            if (fetchXml.Contains("<entity name='processstage'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection(CreateThreeProcessStages());
            if (fetchXml.Contains("<entity name='role'>", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Principal user is missing prvReadRole privilege.");
            return new EntityCollection();
        });

        var tool = new GetBusinessProcessFlowsTool(org);
        var result = tool.get_business_process_flows(bpf_id: BpfId.ToString("D"));

        Assert.IsFalse(result.IsError ?? false, result.GetText());
        Assert.AreEqual(0, org.WriteCount);
        var bpf = result.StructuredContent!.Value.GetProperty("bpf");
        Assert.AreEqual(3, bpf.GetProperty("stages").GetArrayLength());
        Assert.IsFalse(bpf.TryGetProperty("securityRoles", out _), "Permission-denied role query should omit securityRoles without failing.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L387.1 — manage_logic(resource='bpf', action='validate') + direct mutation block
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L387_1_Validate_DefinitionJson_ValidTwoBranchGraph_PassesWithZeroWrites()
    {
        var org = new RecordingFakeOrgService(_ => new EntityCollection());
        var conn = CreateBundle(org);
        var definition = new JsonObject
        {
            ["name"] = "Sales Two-Branch BPF",
            ["primary_entity"] = "opportunity",
            ["stages"] = new JsonArray
            {
                new JsonObject
                {
                    ["stage_id"] = "s1",
                    ["stage_name"] = "S1 Qualify",
                    ["primary_entity"] = "opportunity",
                    ["order"] = 1,
                    ["steps"] = new JsonArray
                    {
                        new JsonObject { ["attribute_name"] = "estimatedvalue", ["display_name"] = "Est. Revenue", ["is_required"] = true }
                    },
                    ["branches"] = new JsonArray
                    {
                        new JsonObject { ["branch_label"] = "High", ["condition"] = "estimatedvalue >= 100000", ["target_stage_id"] = "s2" },
                        new JsonObject { ["branch_label"] = "Std", ["condition"] = "estimatedvalue < 100000", ["target_stage_id"] = "s3" }
                    }
                },
                new JsonObject
                {
                    ["stage_id"] = "s2",
                    ["stage_name"] = "S2 Enterprise",
                    ["primary_entity"] = "opportunity",
                    ["order"] = 2,
                    ["steps"] = new JsonArray
                    {
                        new JsonObject { ["attribute_name"] = "new_vpapproval", ["is_required"] = true }
                    }
                },
                new JsonObject
                {
                    ["stage_id"] = "s3",
                    ["stage_name"] = "S3 Standard",
                    ["primary_entity"] = "opportunity",
                    ["order"] = 3,
                    ["steps"] = new JsonArray
                    {
                        new JsonObject { ["attribute_name"] = "new_standardcheck", ["is_required"] = false }
                    }
                }
            }
        };

        var payload = McpPayload.From(new JsonObject { ["definition"] = definition });
        var result = await BpfGraphOperations.RunAsync(conn, "validate", null, null, null, null, payload, CancellationToken.None);

        Assert.IsFalse(result.IsError ?? false, result.GetText());
        Assert.AreEqual(0, org.WriteCount);
        Assert.AreEqual(0, org.TotalCallCount, "Offline definition validation must not call Dataverse.");

        var root = result.StructuredContent!.Value;
        Assert.IsTrue(root.GetProperty("valid").GetBoolean());
        Assert.AreEqual(0, root.GetProperty("errorCount").GetInt32());
        Assert.AreEqual(3, root.GetProperty("stageCount").GetInt32());
        Assert.AreEqual(2, root.GetProperty("edgeCount").GetInt32());
        Assert.AreEqual(3, root.GetProperty("reachableStageCount").GetInt32());
        Assert.AreEqual(0, root.GetProperty("unreachableStageCount").GetInt32());
        Assert.AreEqual(0, root.GetProperty("cycleCount").GetInt32());
    }

    [TestMethod]
    public async Task L387_1_Validate_DefinitionJson_DetectsUnreachableStage_ZeroWrites()
    {
        var org = new RecordingFakeOrgService(_ => new EntityCollection());
        var conn = CreateBundle(org);
        var definition = new JsonObject
        {
            ["name"] = "Unreachable BPF",
            ["primary_entity"] = "opportunity",
            ["stages"] = new JsonArray
            {
                new JsonObject
                {
                    ["stage_id"] = "s1",
                    ["stage_name"] = "S1",
                    ["primary_entity"] = "opportunity",
                    ["branches"] = new JsonArray
                    {
                        new JsonObject { ["condition"] = "estimatedvalue >= 100000", ["target_stage_id"] = "s2" }
                    }
                },
                new JsonObject { ["stage_id"] = "s2", ["stage_name"] = "S2", ["primary_entity"] = "opportunity" },
                new JsonObject { ["stage_id"] = "s3", ["stage_name"] = "S3 Orphan", ["primary_entity"] = "opportunity" }
            }
        };

        var result = await BpfGraphOperations.RunAsync(conn, "validate", null, null, null, null,
            McpPayload.From(new JsonObject { ["definition"] = definition }), CancellationToken.None);

        Assert.IsFalse(result.IsError ?? false, result.GetText());
        Assert.AreEqual(0, org.WriteCount);
        var root = result.StructuredContent!.Value;
        Assert.IsFalse(root.GetProperty("valid").GetBoolean());
        Assert.AreEqual(1, root.GetProperty("unreachableStageCount").GetInt32());

        var issues = root.GetProperty("issues").EnumerateArray().ToList();
        Assert.IsTrue(issues.Any(i =>
            i.GetProperty("code").GetString() == "unreachable_stage" &&
            i.GetProperty("stageId").GetString() == "s3"));
    }

    [TestMethod]
    public async Task L387_1_Validate_DefinitionJson_DetectsCycle_ZeroWrites()
    {
        var org = new RecordingFakeOrgService(_ => new EntityCollection());
        var conn = CreateBundle(org);
        var definition = new JsonObject
        {
            ["name"] = "Cyclic BPF",
            ["primary_entity"] = "opportunity",
            ["stages"] = new JsonArray
            {
                new JsonObject
                {
                    ["stage_id"] = "s1",
                    ["stage_name"] = "S1",
                    ["primary_entity"] = "opportunity",
                    ["next_stage_id"] = "s2"
                },
                new JsonObject
                {
                    ["stage_id"] = "s2",
                    ["stage_name"] = "S2",
                    ["primary_entity"] = "opportunity",
                    ["branches"] = new JsonArray
                    {
                        new JsonObject { ["condition"] = "statecode == 0", ["target_stage_id"] = "s1" }
                    }
                }
            }
        };

        var result = await BpfGraphOperations.RunAsync(conn, "validate", null, null, null, null,
            McpPayload.From(new JsonObject { ["definition"] = definition }), CancellationToken.None);

        Assert.IsFalse(result.IsError ?? false, result.GetText());
        Assert.AreEqual(0, org.WriteCount);
        var root = result.StructuredContent!.Value;
        Assert.IsFalse(root.GetProperty("valid").GetBoolean());
        Assert.IsTrue(root.GetProperty("cycleCount").GetInt32() >= 1);

        var issues = root.GetProperty("issues").EnumerateArray().ToList();
        Assert.IsTrue(issues.Any(i => i.GetProperty("code").GetString() == "cycle_detected"));
    }

    [TestMethod]
    public async Task L387_1_Validate_DefinitionJson_DetectsDanglingBranchEmptyConditionAndInvalidFields_ZeroWrites()
    {
        var org = new RecordingFakeOrgService(_ => new EntityCollection());
        var conn = CreateBundle(org);
        var definition = new JsonObject
        {
            ["name"] = "Broken Branches BPF",
            ["primary_entity"] = "opportunity",
            ["stages"] = new JsonArray
            {
                new JsonObject
                {
                    ["stage_id"] = "s1",
                    ["stage_name"] = "S1",
                    ["primary_entity"] = "opportunity",
                    ["order"] = 1,
                    ["steps"] = new JsonArray
                    {
                        new JsonObject { ["display_name"] = "Missing Field Step", ["is_required"] = true }
                    },
                    ["branches"] = new JsonArray
                    {
                        new JsonObject { ["branch_label"] = "Ghost", ["condition"] = "", ["target_stage_id"] = "s999" }
                    }
                },
                new JsonObject
                {
                    ["stage_id"] = "s1", // duplicate stageId + duplicate order + invalid entity
                    ["stage_name"] = "S1 Duplicate",
                    ["primary_entity"] = "none",
                    ["order"] = 1
                }
            }
        };

        var result = await BpfGraphOperations.RunAsync(conn, "validate", null, null, null, null,
            McpPayload.From(new JsonObject { ["definition"] = definition }), CancellationToken.None);

        Assert.IsFalse(result.IsError ?? false, result.GetText());
        Assert.AreEqual(0, org.WriteCount);
        var root = result.StructuredContent!.Value;
        Assert.IsFalse(root.GetProperty("valid").GetBoolean());

        var codes = root.GetProperty("issues").EnumerateArray()
            .Select(i => i.GetProperty("code").GetString())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.IsTrue(codes.Contains("dangling_branch_target"), "Must detect branch pointing to non-existent stage.");
        Assert.IsTrue(codes.Contains("empty_branch_condition"), "Must detect empty condition on non-else branch.");
        Assert.IsTrue(codes.Contains("duplicate_stage_id"), "Must detect duplicate stageId.");
        Assert.IsTrue(codes.Contains("conflicting_stage_order"), "Must detect conflicting duplicate order.");
        Assert.IsTrue(codes.Contains("invalid_stage_entity"), "Must detect invalid stage entity.");
        Assert.IsTrue(codes.Contains("missing_step_field"), "Must detect required step missing attributeName.");
    }

    [TestMethod]
    public async Task L387_1_Validate_DefinitionJson_DetectsEmptyStagesAndMissingPrimaryEntity_ZeroWrites()
    {
        var org = new RecordingFakeOrgService(_ => new EntityCollection());
        var conn = CreateBundle(org);
        var definition = new JsonObject
        {
            ["name"] = "Empty BPF",
            ["stages"] = new JsonArray()
        };

        var result = await BpfGraphOperations.RunAsync(conn, "validate", null, null, null, null,
            McpPayload.From(new JsonObject { ["definition"] = definition }), CancellationToken.None);

        Assert.IsFalse(result.IsError ?? false, result.GetText());
        Assert.AreEqual(0, org.WriteCount);
        var root = result.StructuredContent!.Value;
        Assert.IsFalse(root.GetProperty("valid").GetBoolean());
        Assert.AreEqual(0, root.GetProperty("stageCount").GetInt32());

        var codes = root.GetProperty("issues").EnumerateArray()
            .Select(i => i.GetProperty("code").GetString())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.IsTrue(codes.Contains("empty_stages"));
        Assert.IsTrue(codes.Contains("missing_primary_entity"));
    }

    [TestMethod]
    public async Task L387_1_Validate_LiveBpf_WarnsOnActiveInstances_ZeroWrites()
    {
        var clientData = BuildTwoBranchClientData();
        var org = new RecordingFakeOrgService(fetchXml =>
        {
            if (fetchXml.Contains("<entity name='workflow'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection([CreateBpfWorkflowEntity(clientData, stateCode: 1)]);
            if (fetchXml.Contains("<entity name='processstage'>", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection(CreateThreeProcessStages());
            if (fetchXml.Contains("<entity name='new_enterprisesalesprocess'>", StringComparison.OrdinalIgnoreCase))
            {
                var agg = new Entity("new_enterprisesalesprocess")
                {
                    ["activeCount"] = new AliasedValue("new_enterprisesalesprocess", "businessprocessflowinstanceid", 7)
                };
                return new EntityCollection([agg]);
            }
            return new EntityCollection();
        });

        var conn = CreateBundle(org);
        var result = await BpfGraphOperations.RunAsync(
            conn, "validate", BpfId.ToString("D"), null, null, null, McpPayload.From(null), CancellationToken.None);

        Assert.IsFalse(result.IsError ?? false, result.GetText());
        Assert.AreEqual(0, org.WriteCount, "Live BPF validate must perform 0 writes.");

        var root = result.StructuredContent!.Value;
        Assert.IsTrue(root.GetProperty("valid").GetBoolean());
        Assert.AreEqual("live", root.GetProperty("mode").GetString());
        Assert.AreEqual(7, root.GetProperty("activeInstanceCount").GetInt32());
        Assert.AreEqual(3, root.GetProperty("stageCount").GetInt32());
        Assert.AreEqual(2, root.GetProperty("edgeCount").GetInt32());

        var issues = root.GetProperty("issues").EnumerateArray().ToList();
        Assert.IsTrue(issues.Any(i =>
            i.GetProperty("severity").GetString() == "warning" &&
            i.GetProperty("code").GetString() == "active_instances_impact"));
    }

    [TestMethod]
    public async Task L387_1_BlockDirectStageMutation_CreateAndUpdateViaClientData_BlockedWithZeroWrites()
    {
        var org = new RecordingFakeOrgService(_ => new EntityCollection());
        var conn = CreateBundle(org);

        foreach (var blockedAction in new[] { "create", "update", "create_stage", "update_stage", "patch_clientdata" })
        {
            var result = await BpfGraphOperations.RunAsync(
                conn, blockedAction, BpfId.ToString("D"), "Sales BPF", "opportunity", null,
                McpPayload.From(null), CancellationToken.None);

            Assert.IsTrue(result.IsError ?? false, $"Action '{blockedAction}' must be blocked.");
            var text = result.GetText();
            Assert.IsTrue(text.Contains("processstage.clientdata", StringComparison.OrdinalIgnoreCase), text);
            Assert.IsTrue(text.Contains("UpdateProcessStages", StringComparison.OrdinalIgnoreCase), text);
            var details = result.StructuredContent!.Value.GetProperty("details");
            Assert.AreEqual("blocked_platform_limit", details.GetProperty("status").GetString());
            Assert.AreEqual(0, details.GetProperty("writeCount").GetInt32());
        }

        Assert.AreEqual(0, org.WriteCount, "Blocked stage mutations must perform 0 writes.");
        Assert.AreEqual(0, org.TotalCallCount, "Blocked stage mutations must perform 0 Dataverse requests.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L387.3 — manage_logic(resource='bpf', action='undo') blocked with 0 writes
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L387_3_UndoBpf_EvenWithValidBackupJson_BlockedWithZeroWrites()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"devkit-bpf-undo-test-{Guid.NewGuid():N}.delete.bpf.json");
        await File.WriteAllTextAsync(tempFile, JsonSerializer.Serialize(new
        {
            resource = "bpf",
            action = "delete",
            data = new { workflowId = BpfId, name = "Enterprise Sales Process", category = 4, primaryEntity = "opportunity" }
        }));

        try
        {
            var org = new RecordingFakeOrgService(_ => new EntityCollection());
            var conn = CreateBundle(org);
            var payload = McpPayload.From(new JsonObject { ["backup_path"] = tempFile });

            var result = await BpfGraphOperations.RunAsync(
                conn, "undo", null, null, null, null, payload, CancellationToken.None);

            Assert.IsTrue(result.IsError ?? false, "BPF undo must be blocked even when backup_path is valid JSON.");
            var text = result.GetText();
            Assert.IsTrue(text.Contains("RestoreComponentVersion", StringComparison.OrdinalIgnoreCase), text);
            Assert.IsTrue(text.Contains("traversedpath", StringComparison.OrdinalIgnoreCase), text);
            Assert.IsTrue(text.Contains("Solution", StringComparison.OrdinalIgnoreCase), text);

            var details = result.StructuredContent!.Value.GetProperty("details");
            Assert.AreEqual("blocked_undo_not_supported", details.GetProperty("status").GetString());
            Assert.AreEqual(0, details.GetProperty("writeCount").GetInt32());
            Assert.AreEqual(0, org.WriteCount, "BPF undo must execute 0 writes.");
            Assert.AreEqual(0, org.TotalCallCount, "BPF undo must execute 0 Dataverse requests.");

            // Also verify AutomationDelete.UndoAsync blocks bpf with 0 writes
            var deleteUndoResult = await AutomationDelete.UndoAsync(conn, "bpf", tempFile, null, CancellationToken.None);
            Assert.IsTrue(deleteUndoResult.IsError ?? false);
            Assert.AreEqual(0, org.WriteCount);
            Assert.AreEqual(0, org.TotalCallCount);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Fake IOrganizationService recording all read/write requests
    // ─────────────────────────────────────────────────────────────────────────

    private sealed class RecordingFakeOrgService(Func<string, EntityCollection> onFetch) : IOrganizationService
    {
        public int WriteCount { get; private set; }
        public int ReadCount { get; private set; }
        public int TotalCallCount => WriteCount + ReadCount;

        public Guid Create(Entity entity)
        {
            WriteCount++;
            throw new AssertFailedException($"Unexpected Create write on '{entity.LogicalName}'.");
        }

        public void Update(Entity entity)
        {
            WriteCount++;
            throw new AssertFailedException($"Unexpected Update write on '{entity.LogicalName}'.");
        }

        public void Delete(string entityName, Guid id)
        {
            WriteCount++;
            throw new AssertFailedException($"Unexpected Delete write on '{entityName}'.");
        }

        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            WriteCount++;
            throw new AssertFailedException($"Unexpected Associate write on '{entityName}'.");
        }

        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            WriteCount++;
            throw new AssertFailedException($"Unexpected Disassociate write on '{entityName}'.");
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            WriteCount++;
            throw new AssertFailedException($"Unexpected Execute request '{request.RequestName}'.");
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            ReadCount++;
            return new Entity(entityName, id);
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            ReadCount++;
            var fetchXml = query is FetchExpression fe ? fe.Query : "";
            return onFetch(fetchXml);
        }
    }
}
