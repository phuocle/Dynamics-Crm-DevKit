#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetWorkflows;

[TestClass]
public sealed class BpfGraphOperationsCoverageTests
{
    private const string ComplexBpfJson = """
        {
          "steps": {
            "list": [
              {
                "__class": "StageStep:#Microsoft.Crm.Workflow.ObjectModel",
                "stageId": "11111111-1111-1111-1111-111111111111",
                "description": "Qualify Stage",
                "stageCategory": 0,
                "entityName": "lead",
                "steps": {
                  "list": [
                    {
                      "__class": "ControlStep:#Microsoft.Crm.Workflow.ObjectModel",
                      "controlId": "subject",
                      "description": "Topic",
                      "isProcessRequired": true
                    }
                  ]
                }
              },
              {
                "__class": "ConditionStep:#Microsoft.Crm.Workflow.ObjectModel",
                "branchLabel": "Big Deal?",
                "conditionExpression": {
                  "logicalOperator": "OR",
                  "conditions": [
                    { "attributeName": "estimatedvalue", "operator": 2, "value": 100000 },
                    { "attributeName": "parentaccountid", "operator": 13 }
                  ]
                },
                "thenSteps": {
                  "list": [
                    {
                      "__class": "StageStep:#Microsoft.Crm.Workflow.ObjectModel",
                      "stageId": "22222222-2222-2222-2222-222222222222",
                      "description": "Executive Approval",
                      "stageCategory": 7,
                      "entityName": "opportunity"
                    }
                  ]
                },
                "elseBranch": {
                  "__class": "StageStep:#Microsoft.Crm.Workflow.ObjectModel",
                  "stageId": "33333333-3333-3333-3333-333333333333",
                  "description": "Standard Close",
                  "stageCategory": 3,
                  "entityName": "opportunity"
                }
              },
              {
                "__class": "ConditionStep:#Microsoft.Crm.Workflow.ObjectModel",
                "steps": {
                  "list": [
                    {
                      "__class": "ConditionStep:#Microsoft.Crm.Workflow.ObjectModel",
                      "branchLabel": "Nested ElseIf",
                      "condition": { "attributeName": "description", "operator": "IsNull" },
                      "targetStageId": "33333333-3333-3333-3333-333333333333",
                      "elseTargetStageId": "99999999-9999-9999-9999-999999999999"
                    }
                  ]
                }
              }
            ]
          }
        }
        """;

    [TestMethod]
    public void ParseClientData_HandlesCompoundConditionsThenElseAndNestedBranches()
    {
        var parsed = BpfGraphOperations.ParseClientData(ComplexBpfJson);
        Assert.IsNotNull(parsed);
        Assert.IsTrue(parsed.Stages.Count >= 3);
    }

    [TestMethod]
    public void ParseClientData_EmptyOrInvalidJson_ReturnsEmptyWithoutThrow()
    {
        var empty = BpfGraphOperations.ParseClientData("");
        Assert.AreEqual(0, empty.Stages.Count);

        var invalid = BpfGraphOperations.ParseClientData("{not-json");
        Assert.AreEqual(0, invalid.Stages.Count);
    }
}
