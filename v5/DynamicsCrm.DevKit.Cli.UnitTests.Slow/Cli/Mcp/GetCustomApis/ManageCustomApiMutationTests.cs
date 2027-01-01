using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetCustomApis;

[TestClass]
public sealed class ManageCustomApiMutationTests
{
    private FakeSdkClient _fake = null!;
    private Guid _publisherId;
    private Guid _solutionId;
    private Guid _existingApiId;
    private Guid _existingReqParamId;
    private Guid _existingRespPropId;
    private string _publisherPrefix = "ntf";
    private bool _existingApiIsManaged;
    private EntityReference? _fxExpression;
    private bool _rejectTransaction;
    private readonly List<ExecuteTransactionRequest> _transactions = [];
    private readonly List<CreateRequest> _createdRequests = [];
    private readonly List<Entity> _updatedEntities = [];
    private readonly List<(string EntityName, Guid Id)> _deletedRecords = [];

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _publisherId = Guid.NewGuid();
        _solutionId = Guid.NewGuid();
        _existingApiId = Guid.NewGuid();
        _existingReqParamId = Guid.NewGuid();
        _existingRespPropId = Guid.NewGuid();
        _publisherPrefix = "ntf";
        _existingApiIsManaged = false;
        _fxExpression = null;
        _rejectTransaction = false;
        _transactions.Clear();
        _createdRequests.Clear();
        _updatedEntities.Clear();
        _deletedRecords.Clear();

        _fake.OnExecute = request =>
        {
            if (request is ExecuteTransactionRequest transaction)
            {
                _transactions.Add(transaction);
                if (_rejectTransaction)
                    throw new InvalidOperationException("Dataverse rejected the transaction.");

                foreach (var operation in transaction.Requests)
                {
                    switch (operation)
                    {
                        case CreateRequest create:
                            _createdRequests.Add(create);
                            break;
                        case UpdateRequest update:
                            _updatedEntities.Add(update.Target);
                            break;
                        case DeleteRequest delete:
                            _deletedRecords.Add((delete.Target.LogicalName, delete.Target.Id));
                            break;
                        default:
                            throw new InvalidOperationException($"Unexpected transaction operation: {operation.RequestName}");
                    }
                }
                return new ExecuteTransactionResponse();
            }
            if (request is CreateRequest createReq)
            {
                _createdRequests.Add(createReq);
                return new CreateResponse { Results = { ["id"] = createReq.Target.Id } };
            }
            if (request is UpdateRequest updateReq)
            {
                _updatedEntities.Add(updateReq.Target);
                return new UpdateResponse();
            }
            if (request is DeleteRequest deleteReq)
            {
                _deletedRecords.Add((deleteReq.Target.LogicalName, deleteReq.Target.Id));
                return new DeleteResponse();
            }
            if (request is RetrieveRequest retrieveReq)
            {
                if (retrieveReq.Target.LogicalName == "publisher")
                {
                    return new RetrieveResponse
                    {
                        Results =
                        {
                            ["Entity"] = new Entity("publisher", _publisherId)
                            {
                                ["customizationprefix"] = _publisherPrefix,
                                ["customizationoptionvalueprefix"] = 55555
                            }
                        }
                    };
                }
                if (retrieveReq.Target.LogicalName == "customapi")
                {
                    var api = new Entity("customapi", _existingApiId)
                    {
                        ["uniquename"] = "ntf_SendNotification",
                        ["displayname"] = "Send Notification",
                        ["ismanaged"] = _existingApiIsManaged
                    };
                    if (_fxExpression is not null && retrieveReq.ColumnSet.Columns.Contains("fxexpressionid"))
                        api["fxexpressionid"] = _fxExpression;
                    return new RetrieveResponse { Results = { ["Entity"] = api } };
                }
            }
            if (request is RetrieveMultipleRequest rmReq)
            {
                var entityName = (rmReq.Query as QueryExpression)?.EntityName;
                if (entityName == "solution")
                {
                    var sol = new Entity("solution", _solutionId)
                    {
                        ["uniquename"] = "notification",
                        ["friendlyname"] = "Notification",
                        ["ismanaged"] = false,
                        ["publisherid"] = new EntityReference("publisher", _publisherId)
                    };
                    return new RetrieveMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection([sol]) } };
                }
                if (entityName == "customapi")
                {
                    var qe = (QueryExpression)rmReq.Query;
                    var hasEqCondition = qe.Criteria.Conditions.Any(c =>
                        c.AttributeName == "uniquename" && c.Operator == ConditionOperator.Equal &&
                        string.Equals(c.Values.FirstOrDefault()?.ToString(), "ntf_NewApi", StringComparison.OrdinalIgnoreCase));
                    if (hasEqCondition)
                        return new RetrieveMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } };

                    var existing = new Entity("customapi", _existingApiId)
                    {
                        ["uniquename"] = "ntf_SendNotification",
                        ["name"] = "ntf_SendNotification",
                        ["displayname"] = "Send Notification"
                    };
                    return new RetrieveMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection([existing]) } };
                }
                if (entityName == "customapirequestparameter")
                {
                    var p = new Entity("customapirequestparameter", _existingReqParamId)
                    {
                        ["uniquename"] = "ntf_To",
                        ["name"] = "ntf_To",
                        ["type"] = new OptionSetValue(10),
                        ["isoptional"] = true
                    };
                    return new RetrieveMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection([p]) } };
                }
                if (entityName == "customapiresponseproperty")
                {
                    var r = new Entity("customapiresponseproperty", _existingRespPropId)
                    {
                        ["uniquename"] = "ntf_IsSuccess",
                        ["name"] = "ntf_IsSuccess",
                        ["type"] = new OptionSetValue(0)
                    };
                    return new RetrieveMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection([r]) } };
                }
            }
            return new OrganizationResponse();
        };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private ManageCustomApiTool CreateTool(bool dryRun = false) =>
        new(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun, bypassElicitation: true));

    [TestMethod]
    public void Create_WithParamsAndSolution_AppliesSolutionUniqueNameToAllCreatedRecords()
    {
        var tool = CreateTool();
        var res = tool.manage_custom_api(
            action: "create",
            api_name: "ntf_NewApi",
            display_name: "New API",
            description: "Test custom API",
            solution_name: "notification",
            request_parameters: "[{\"name\":\"ntf_Input\",\"type\":\"String\",\"is_optional\":true}]",
            response_properties: "[{\"name\":\"ntf_Output\",\"type\":\"Boolean\"}]");

        Assert.IsFalse(res.IsError == true, res.GetText());
        Assert.AreEqual(1, _transactions.Count);
        Assert.AreEqual(3, _createdRequests.Count);
        Assert.IsTrue(_createdRequests.All(r => (string)r["SolutionUniqueName"] == "notification"));
        Assert.AreEqual("customapi", _createdRequests[0].Target.LogicalName);
        Assert.AreEqual("customapirequestparameter", _createdRequests[1].Target.LogicalName);
        Assert.AreEqual("customapiresponseproperty", _createdRequests[2].Target.LogicalName);
        var apiId = _createdRequests[0].Target.Id;
        Assert.AreNotEqual(Guid.Empty, apiId);
        Assert.AreEqual(apiId.ToString(), res.StructuredContent!.Value.GetProperty("customApiId").GetString());
        foreach (var child in _createdRequests.Skip(1))
            Assert.AreEqual(apiId, child.Target.GetAttributeValue<EntityReference>("customapiid").Id);
    }

    [TestMethod]
    public void Create_WithoutChildren_SendsSingleCreateRequest()
    {
        var res = CreateTool().manage_custom_api(
            action: "create", api_name: "ntf_NewApi", display_name: "New API", solution_name: "notification");

        Assert.IsFalse(res.IsError == true, res.GetText());
        Assert.AreEqual(0, _transactions.Count);
        Assert.AreEqual(1, _createdRequests.Count);
        Assert.AreEqual("notification", _createdRequests[0]["SolutionUniqueName"]);
    }

    [TestMethod]
    public void Create_PrefixMismatch_ReturnsError()
    {
        var tool = CreateTool();
        var res = tool.manage_custom_api(
            action: "create",
            api_name: "ab_WrongPrefix",
            display_name: "Wrong Prefix",
            solution_name: "notification");

        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(res.GetText(), "ntf_");
        Assert.AreEqual(0, _createdRequests.Count);
    }

    [TestMethod]
    public void Create_ReservedNewPrefix_ReturnsError()
    {
        _publisherPrefix = "new";
        var tool = CreateTool();
        var res = tool.manage_custom_api(
            action: "create",
            display_name: "Blocked API",
            solution_name: "notification");

        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(res.GetText(), "reserved prefix 'new'");
    }

    [TestMethod]
    public void Create_RejectsMissingAndInvalidArguments()
    {
        var tool = CreateTool();

        var missingSolution = tool.manage_custom_api(action: "create", display_name: "New API");
        Assert.IsTrue(missingSolution.IsError == true);
        StringAssert.Contains(missingSolution.GetText(), "solution_name is required");

        var missingDisplayName = tool.manage_custom_api(action: "create", solution_name: "notification");
        Assert.IsTrue(missingDisplayName.IsError == true);
        StringAssert.Contains(missingDisplayName.GetText(), "display_name is required");

        var invalidBinding = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", binding_type: "Unknown");
        Assert.IsTrue(invalidBinding.IsError == true);
        StringAssert.Contains(invalidBinding.GetText(), "Invalid binding_type");

        var globalWithEntity = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", entity_name: "account");
        Assert.IsTrue(globalWithEntity.IsError == true);
        StringAssert.Contains(globalWithEntity.GetText(), "entity_name must be omitted");

        var entityWithoutName = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", binding_type: "Entity");
        Assert.IsTrue(entityWithoutName.IsError == true);
        StringAssert.Contains(entityWithoutName.GetText(), "entity_name is required");

        var invalidProcessingType = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", allowed_custom_processing_step_type: "Later");
        Assert.IsTrue(invalidProcessingType.IsError == true);
        StringAssert.Contains(invalidProcessingType.GetText(), "Invalid allowed_custom_processing_step_type");

        var invalidRequestJson = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", request_parameters: "{");
        Assert.IsTrue(invalidRequestJson.IsError == true);
        StringAssert.Contains(invalidRequestJson.GetText(), "Invalid JSON in request_parameters");

        var invalidResponseJson = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", response_properties: "{}");
        Assert.IsTrue(invalidResponseJson.IsError == true);
        StringAssert.Contains(invalidResponseJson.GetText(), "response_properties must be a JSON array");

        var missingParameterName = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", request_parameters: "[{}]");
        Assert.IsTrue(missingParameterName.IsError == true);
        StringAssert.Contains(missingParameterName.GetText(), "must include a non-empty 'name'");

        var scalarParameterArray = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", request_parameters: "[1]");
        Assert.IsTrue(scalarParameterArray.IsError == true);
        StringAssert.Contains(scalarParameterArray.GetText(), "Each parameter entry must be a JSON object");

        var missingParameterType = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", request_parameters: "[{\"name\":\"ntf_A\"}]");
        Assert.IsTrue(missingParameterType.IsError == true);
        StringAssert.Contains(missingParameterType.GetText(), "requires 'type'");

        var duplicateParameterName = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API",
            request_parameters: "[{\"name\":\"ntf_A\",\"type\":\"String\"},{\"name\":\"ntf_A\",\"type\":\"Integer\"}]");
        Assert.IsTrue(duplicateParameterName.IsError == true);
        StringAssert.Contains(duplicateParameterName.GetText(), "Duplicate parameter name");

        var unknownParameterType = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API",
            request_parameters: "[{\"name\":\"ntf_A\",\"type\":\"Unknown\"}]");
        Assert.IsTrue(unknownParameterType.IsError == true);
        StringAssert.Contains(unknownParameterType.GetText(), "Invalid parameter type");

        var unknownParameterTypeCode = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API",
            request_parameters: "[{\"name\":\"ntf_A\",\"type\":99}]");
        Assert.IsTrue(unknownParameterTypeCode.IsError == true);
        StringAssert.Contains(unknownParameterTypeCode.GetText(), "Invalid parameter type code");

        var scalarRequest = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", request_parameters: "42");
        Assert.IsTrue(scalarRequest.IsError == true);
        StringAssert.Contains(scalarRequest.GetText(), "request_parameters must be a JSON array");

        var nonObjectParameter = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API", response_properties: "[null]");
        Assert.IsTrue(nonObjectParameter.IsError == true);
        StringAssert.Contains(nonObjectParameter.GetText(), "Each parameter entry must be a JSON object");

        var fractionalParameterType = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API",
            request_parameters: "[{\"name\":\"ntf_A\",\"type\":1.5}]");
        Assert.IsTrue(fractionalParameterType.IsError == true);
        StringAssert.Contains(fractionalParameterType.GetText(), "requires 'type'");

        var missingResponseType = tool.manage_custom_api(action: "create", solution_name: "notification", display_name: "New API",
            response_properties: "[{\"name\":\"ntf_A\"}]");
        Assert.IsTrue(missingResponseType.IsError == true);
        StringAssert.Contains(missingResponseType.GetText(), "requires 'type'");
    }

    [TestMethod]
    public void Create_ParsesNumericTypeCodesAndParameterFieldAliases()
    {
        var requestParameters = """[{"uniqueName":"ntf_Bool","type":0,"isOptional":true,"displayName":"Boolean value","logicalEntityName":"account"},{"unique_name":"ntf_String","type":"StringArray","is_optional":false,"description":"Text values"}]""";
        var responseProperties = """[{"uniqueName":"ntf_Result","type":"Guid","displayName":"Result id","logicalEntityName":"account"}]""";

        var result = CreateTool().manage_custom_api(action: "create", api_name: "ntf_NewApi", display_name: "Parse Coverage",
            solution_name: "notification", request_parameters: requestParameters, response_properties: responseProperties);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(4, _createdRequests.Count);
        var boolParameter = _createdRequests[1].Target;
        Assert.AreEqual("ntf_Bool", boolParameter.GetAttributeValue<string>("uniquename"));
        Assert.AreEqual(new OptionSetValue(0), boolParameter.GetAttributeValue<OptionSetValue>("type"));
        Assert.AreEqual("Boolean value", boolParameter.GetAttributeValue<string>("displayname"));
        Assert.AreEqual("account", boolParameter.GetAttributeValue<string>("logicalentityname"));
        Assert.IsTrue(boolParameter.GetAttributeValue<bool>("isoptional"));
        Assert.AreEqual("Text values", _createdRequests[2].Target.GetAttributeValue<string>("description"));
        Assert.AreEqual(new OptionSetValue(12), _createdRequests[3].Target.GetAttributeValue<OptionSetValue>("type"));
    }

    [TestMethod]
    public void Create_DryRun_DoesNotExecuteWrites()
    {
        var tool = CreateTool(dryRun: true);
        var res = tool.manage_custom_api(
            action: "create",
            api_name: "ntf_NewApi",
            display_name: "New API",
            solution_name: "notification",
            request_parameters: "[{\"name\":\"ntf_Input\",\"type\":\"String\"}]");

        Assert.IsFalse(res.IsError == true, res.GetText());
        StringAssert.StartsWith(res.GetText(), "[DryRun]");
        var json = res.StructuredContent!.Value;
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        Assert.IsFalse(json.GetProperty("isAddToSolution").GetBoolean());
        Assert.AreEqual("none", json.GetProperty("addToSolutionMethod").GetString());
        Assert.AreEqual(0, _transactions.Count);
    }

    [TestMethod]
    public void Update_MetadataAndParameters_AppliesAddUpdateRemove()
    {
        var tool = CreateTool();
        var res = tool.manage_custom_api(
            action: "update",
            api_name: "ntf_SendNotification",
            display_name: "Send Notification v2",
            solution_name: "notification",
            allowed_custom_processing_step_type: "None",
            workflow_sdk_step_enabled: false,
            request_parameters: """
                [
                  {"action":"add","name":"ntf_Cc","type":"String","is_optional":true},
                  {"action":"update","name":"ntf_To","type":"String","is_optional":true,"description":"Updated To"}
                ]
                """,
            response_properties: "[{\"action\":\"remove\",\"name\":\"ntf_IsSuccess\"}]");

        Assert.IsFalse(res.IsError == true, res.GetText());
        Assert.AreEqual(1, _transactions.Count);
        Assert.AreEqual(4, _transactions[0].Requests.Count);
        Assert.AreEqual(2, _updatedEntities.Count); // customapi + customapirequestparameter
        CollectionAssert.AreEquivalent(new[] { "displayname" }, _updatedEntities[0].Attributes.Keys.ToArray());
        CollectionAssert.AreEquivalent(new[] { "description" }, _updatedEntities[1].Attributes.Keys.ToArray());
        Assert.AreEqual(1, _createdRequests.Count); // added ntf_Cc
        Assert.AreEqual("notification", _createdRequests[0]["SolutionUniqueName"]);
        Assert.AreEqual(1, _deletedRecords.Count); // removed ntf_IsSuccess
    }

    [TestMethod]
    public void Update_DryRun_DoesNotExecuteWrites()
    {
        var res = CreateTool(dryRun: true).manage_custom_api(
            action: "update", api_name: "ntf_SendNotification", display_name: "New display name",
            request_parameters: """[{"action":"add","name":"ntf_Input","type":"String"}]""");

        Assert.IsFalse(res.IsError == true, res.GetText());
        Assert.AreEqual("not_executed", res.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, _transactions.Count);
        Assert.AreEqual(0, _createdRequests.Count);
        Assert.AreEqual(0, _updatedEntities.Count);
    }

    [TestMethod]
    public void Update_InvalidChildMutationPlans_ReturnErrorsBeforeWrites()
    {
        var tool = CreateTool();
        var invalidPlans = new[]
        {
            ("request", """[{"action":"remove","name":"ntf_Ghost"}]""", "not found on this Custom API"),
            ("request", """[{"action":"add","name":"ntf_To","type":"String"}]""", "already exists"),
            ("request", """[{"action":"update","name":"ntf_Ghost","description":"x"}]""", "not found on this Custom API"),
            ("request", """[{"action":"replace","name":"ntf_To","type":"String"}]""", "Invalid item action"),
            ("request", """[{"action":"update","name":"ntf_To","type":"Boolean"}]""", "Cannot change type"),
            ("request", """[{"action":"update","name":"ntf_To","is_optional":false}]""", "Cannot change is_optional")
        };

        foreach (var (kind, json, expectedMessage) in invalidPlans)
        {
            var result = tool.manage_custom_api(action: "update", api_name: "ntf_SendNotification",
                request_parameters: kind == "request" ? json : null!,
                response_properties: kind == "response" ? json : null!);
            Assert.IsTrue(result.IsError == true, result.GetText());
            StringAssert.Contains(result.GetText(), expectedMessage);
        }

        Assert.AreEqual(0, _transactions.Count);
        Assert.AreEqual(0, _createdRequests.Count);
        Assert.AreEqual(0, _updatedEntities.Count);
        Assert.AreEqual(0, _deletedRecords.Count);
    }

    [TestMethod]
    public async Task Undo_RemoveMembers_PreviewsAndRestoresBothChildKinds()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"devkit-custom-api-undo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        var path = Path.Combine(workspace, "remove-members.customapi.json");
        var apiId = Guid.NewGuid();
        File.WriteAllText(path, TestBackupEnvelopeHelper.Wrap("custom_api", new
        {
            customApiId = apiId,
            uniqueName = "ntf_SendNotification",
            removedRequestParameters = new[]
            {
                new { id = Guid.NewGuid(), uniqueName = "ntf_To", name = "ntf_To", displayName = "To", description = "Recipient", type = 10, isOptional = true, logicalEntityName = (string?)null }
            },
            removedResponseProperties = new[]
            {
                new { id = Guid.NewGuid(), uniqueName = "ntf_Result", name = "ntf_Result", displayName = "Result", description = "Success", type = 0, logicalEntityName = (string?)null, isOptional = (bool?)null }
            }
        }, action: "remove_members", tool: "manage_logic"));

        try
        {
            var dryRunTool = CreateTool(dryRun: true);
            dryRunTool.WorkspaceFolder = workspace;
            var missingApiIdPath = Path.Combine(workspace, "missing-id.customapi.json");
            File.WriteAllText(missingApiIdPath, TestBackupEnvelopeHelper.Wrap("custom_api",
                new { uniqueName = "ntf_SendNotification" }, action: "remove_members", tool: "manage_logic"));
            var missingApiId = await dryRunTool.manage_custom_api_async(action: "undo", backup_path: missingApiIdPath);
            Assert.IsTrue(missingApiId.IsError == true, missingApiId.GetText());
            StringAssert.Contains(missingApiId.GetText(), "is missing customApiId");

            var unresolvedSolution = await dryRunTool.manage_custom_api_async(
                action: "undo", backup_path: path, solution_name: "missing-solution");
            Assert.IsTrue(unresolvedSolution.IsError == true, unresolvedSolution.GetText());

            var preview = await dryRunTool.manage_custom_api_async(action: "undo", backup_path: path);
            Assert.IsFalse(preview.IsError == true, preview.GetText());
            Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(0, _createdRequests.Count);

            var createdChildren = new List<Entity>();
            _fake.OnCreate = entity =>
            {
                createdChildren.Add(entity);
                return entity.Id == Guid.Empty ? Guid.NewGuid() : entity.Id;
            };
            var tool = CreateTool();
            tool.WorkspaceFolder = workspace;
            var result = await tool.manage_custom_api_async(action: "undo", backup_path: path, solution_name: "notification");

            Assert.IsFalse(result.IsError == true, result.GetText());
            var json = result.StructuredContent!.Value;
            Assert.AreEqual("undone", json.GetProperty("status").GetString());
            Assert.AreEqual("notification", json.GetProperty("solutionName").GetString());
            CollectionAssert.AreEqual(new[] { "ntf_To" }, json.GetProperty("requestParametersAdded").EnumerateArray().Select(x => x.GetString()).ToArray());
            CollectionAssert.AreEqual(new[] { "ntf_Result" }, json.GetProperty("responsePropertiesAdded").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.AreEqual(2, createdChildren.Count);
            Assert.AreEqual("customapirequestparameter", createdChildren[0].LogicalName);
            Assert.AreEqual("customapiresponseproperty", createdChildren[1].LogicalName);
            Assert.AreEqual(apiId, createdChildren[0].GetAttributeValue<EntityReference>("customapiid").Id);
            Assert.IsTrue(createdChildren[0].GetAttributeValue<bool>("isoptional"));
            Assert.AreEqual("Recipient", createdChildren[0].GetAttributeValue<string>("description"));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("create")]
    [DataRow("update")]
    public void Write_WhenDataverseRejectsTransaction_ReturnsError(string action)
    {
        _rejectTransaction = true;
        var res = CreateTool().manage_custom_api(
            action: action,
            api_name: action == "create" ? "ntf_NewApi" : "ntf_SendNotification",
            display_name: "New display name",
            solution_name: "notification",
            request_parameters: """[{"action":"add","name":"ntf_Input","type":"String"}]""");

        Assert.IsTrue(res.IsError == true, res.GetText());
        StringAssert.Contains(res.GetText(), "Dataverse rejected the transaction.");
        Assert.AreEqual(1, _transactions.Count);
        Assert.AreEqual(2, _transactions[0].Requests.Count);
        Assert.AreEqual(0, _createdRequests.Count);
        Assert.AreEqual(0, _updatedEntities.Count);
    }

    [TestMethod]
    [DataRow("update")]
    [DataRow("delete")]
    public void Write_WhenApiBacksPowerFxFunction_ReturnsError(string action)
    {
        _fxExpression = new EntityReference("fxexpression", Guid.NewGuid());
        var res = CreateTool().manage_custom_api(
            action: action, api_name: "ntf_SendNotification", display_name: "New display name");

        Assert.IsTrue(res.IsError == true, res.GetText());
        StringAssert.Contains(res.GetText(), "backs a Power Fx function");
        Assert.AreEqual(0, _transactions.Count);
        Assert.AreEqual(0, _deletedRecords.Count);
    }

    [TestMethod]
    [DataRow("allowed_custom_processing_step_type")]
    [DataRow("workflow_sdk_step_enabled")]
    public void Update_WhenApiCreationFieldChanges_ReturnsError(string field)
    {
        var res = CreateTool().manage_custom_api(
            action: "update", api_name: "ntf_SendNotification", display_name: "New display name",
            allowed_custom_processing_step_type: field == "allowed_custom_processing_step_type" ? "AsyncOnly" : null!,
            workflow_sdk_step_enabled: field == "workflow_sdk_step_enabled" ? true : null);

        Assert.IsTrue(res.IsError == true, res.GetText());
        StringAssert.Contains(res.GetText(), $"{field} can only be set when creating");
        Assert.AreEqual(0, _transactions.Count);
        Assert.AreEqual(0, _updatedEntities.Count);
    }

    [TestMethod]
    [DataRow(true, "type", "\"Boolean\"")]
    [DataRow(true, "is_optional", "false")]
    [DataRow(true, "logical_entity_name", "\"account\"")]
    [DataRow(false, "type", "\"String\"")]
    [DataRow(false, "logical_entity_name", "\"account\"")]
    public void Update_WhenChildCreationFieldChanges_ReturnsError(bool isRequest, string field, string value)
    {
        var childName = isRequest ? "ntf_To" : "ntf_IsSuccess";
        var patch = $$"""[{"action":"update","name":"{{childName}}","{{field}}":{{value}}}]""";
        var res = CreateTool().manage_custom_api(
            action: "update", api_name: "ntf_SendNotification", display_name: "New display name",
            request_parameters: isRequest ? patch : null!, response_properties: isRequest ? null! : patch);

        Assert.IsTrue(res.IsError == true, res.GetText());
        StringAssert.Contains(res.GetText(), $"Cannot change {field}");
        Assert.AreEqual(0, _transactions.Count);
        Assert.AreEqual(0, _updatedEntities.Count);
    }

    [TestMethod]
    public void Update_ManagedApi_ReturnsError()
    {
        _existingApiIsManaged = true;
        var tool = CreateTool();
        var res = tool.manage_custom_api(
            action: "update",
            api_name: "ntf_SendNotification",
            display_name: "Should Fail");

        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(res.GetText(), "managed");
        Assert.AreEqual(0, _updatedEntities.Count);
    }

    [TestMethod]
    public void Delete_UnmanagedApi_DeletesRecord()
    {
        var tool = CreateTool();
        var res = tool.manage_custom_api(action: "delete", api_name: "ntf_SendNotification");

        Assert.IsFalse(res.IsError == true, res.GetText());
        Assert.AreEqual(1, _deletedRecords.Count);
        Assert.AreEqual(("customapi", _existingApiId), _deletedRecords[0]);
    }

    [TestMethod]
    public void Delete_ManagedApi_ReturnsError()
    {
        _existingApiIsManaged = true;
        var tool = CreateTool();
        var res = tool.manage_custom_api(action: "delete", api_name: "ntf_SendNotification");

        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(res.GetText(), "managed");
        Assert.AreEqual(0, _deletedRecords.Count);
    }

    [TestMethod]
    public void Delete_DryRun_DoesNotDeleteRecord()
    {
        var tool = CreateTool(dryRun: true);
        var res = tool.manage_custom_api(action: "delete", api_name: "ntf_SendNotification");

        Assert.IsFalse(res.IsError == true, res.GetText());
        StringAssert.StartsWith(res.GetText(), "[DryRun]");
        Assert.AreEqual(0, _deletedRecords.Count);
    }

    [TestMethod]
    public void ExecuteWebApi_BlocksCustomApiWritesAndRedirectsToManageCustomApi()
    {
        var webApi = new ExecuteWebApiTool(null!, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);

        var postApi = webApi.execute_webapi(method: "POST", url: "customapis", body: "{}");
        Assert.IsTrue(postApi.IsError == true);
        StringAssert.Contains(postApi.GetText(), "manage_logic(resource='custom_api')");

        var postParam = webApi.execute_webapi(method: "POST", url: "customapirequestparameters", body: "{}");
        Assert.IsTrue(postParam.IsError == true);
        StringAssert.Contains(postParam.GetText(), "manage_logic(resource='custom_api')");

        var postProp = webApi.execute_webapi(method: "POST", url: "customapiresponseproperties", body: "{}");
        Assert.IsTrue(postProp.IsError == true);
        StringAssert.Contains(postProp.GetText(), "manage_logic(resource='custom_api')");

        var patchApi = webApi.execute_webapi(method: "PATCH", url: $"customapis({_existingApiId})", body: "{}");
        Assert.IsTrue(patchApi.IsError == true);
        StringAssert.Contains(patchApi.GetText(), "manage_logic(resource='custom_api')");

        var deleteApi = webApi.execute_webapi(method: "DELETE", url: $"customapis({_existingApiId})");
        Assert.IsTrue(deleteApi.IsError == true);
        StringAssert.Contains(deleteApi.GetText(), "manage_logic(resource='custom_api')");
    }
}
