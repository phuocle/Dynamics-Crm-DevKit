#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using FakeItEasy;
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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageTable;

[TestClass]
public sealed class TableCapabilitiesTests_Duplicates
{
    private FakeSdkClient _fake = null!;
    private Dictionary<Guid, Entity> _rules = null!;
    private Dictionary<Guid, Entity> _conditions = null!;
    private Dictionary<Guid, Entity> _asyncOps = null!;
    private Dictionary<string, EntityMetadata> _metadata = null!;
    private bool _orgDupDetectionEnabled;
    private int _createCount;
    private int _updateCount;
    private int _deleteCount;
    private int _mergeCount;
    private int _publishRuleCount;
    private int _unpublishRuleCount;
    private int _bulkDetectCount;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _rules = new Dictionary<Guid, Entity>();
        _conditions = new Dictionary<Guid, Entity>();
        _asyncOps = new Dictionary<Guid, Entity>();
        _metadata = new Dictionary<string, EntityMetadata>(StringComparer.OrdinalIgnoreCase);
        _orgDupDetectionEnabled = true;
        _createCount = 0;
        _updateCount = 0;
        _deleteCount = 0;
        _mergeCount = 0;
        _publishRuleCount = 0;
        _unpublishRuleCount = 0;
        _bulkDetectCount = 0;

        SeedDefaultAccountMetadata();
        WireDefaultHandlers();
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private void SeedDefaultAccountMetadata(bool dupDetectionEnabled = true)
    {
        var account = new EntityMetadata { LogicalName = "account" };
        SetProperty(account, nameof(EntityMetadata.IsDuplicateDetectionEnabled), new BooleanManagedProperty(dupDetectionEnabled));

        var nameAttr = new StringAttributeMetadata { LogicalName = "name" };
        SetProperty(nameAttr, nameof(AttributeMetadata.AttributeType), AttributeTypeCode.String);

        var emailAttr = new StringAttributeMetadata { LogicalName = "emailaddress1" };
        SetProperty(emailAttr, nameof(AttributeMetadata.AttributeType), AttributeTypeCode.String);

        var createdOnAttr = new DateTimeAttributeMetadata { LogicalName = "createdon" };
        SetProperty(createdOnAttr, nameof(AttributeMetadata.AttributeType), AttributeTypeCode.DateTime);

        var categoryAttr = new PicklistAttributeMetadata { LogicalName = "accountcategorycode" };
        SetProperty(categoryAttr, nameof(AttributeMetadata.AttributeType), AttributeTypeCode.Picklist);

        SetProperty(account, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            nameAttr, emailAttr, createdOnAttr, categoryAttr
        });

        _metadata["account"] = account;
    }

    private void WireDefaultHandlers()
    {
        _fake.OnCreate = entity =>
        {
            _createCount++;
            var id = entity.Id == Guid.Empty ? Guid.NewGuid() : entity.Id;
            entity.Id = id;
            if (entity.LogicalName == "duplicaterule")
            {
                entity["duplicateruleid"] = id;
                if (!entity.Contains("statecode")) entity["statecode"] = new OptionSetValue(0);
                if (!entity.Contains("statuscode")) entity["statuscode"] = new OptionSetValue(0);
                _rules[id] = entity;
            }
            else if (entity.LogicalName == "duplicaterulecondition")
            {
                entity["duplicateruleconditionid"] = id;
                _conditions[id] = entity;
            }
            return id;
        };

        _fake.OnUpdate = entity =>
        {
            _updateCount++;
            if (entity.LogicalName == "duplicaterule" && _rules.TryGetValue(entity.Id, out var existing))
            {
                foreach (var kv in entity.Attributes)
                    existing[kv.Key] = kv.Value;
            }
        };

        _fake.OnDelete = (entityName, id) =>
        {
            _deleteCount++;
            if (entityName == "duplicaterule")
                _rules.Remove(id);
            else if (entityName == "duplicaterulecondition")
                _conditions.Remove(id);
        };

        _fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "duplicaterule" && _rules.TryGetValue(id, out var rule))
                return rule;
            if (entityName == "asyncoperation" && _asyncOps.TryGetValue(id, out var op))
                return op;
            throw new InvalidOperationException($"Record '{entityName}' ({id:D}) not found.");
        };

        _fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "organization")
                {
                    return new EntityCollection([new Entity("organization", Guid.NewGuid())
                    {
                        ["isduplicatedetectionenabled"] = _orgDupDetectionEnabled
                    }]);
                }

                if (qe.EntityName == "duplicaterule")
                {
                    IEnumerable<Entity> matched = _rules.Values;
                    foreach (var c in qe.Criteria.Conditions)
                    {
                        if (c.AttributeName == "duplicateruleid" && c.Values.FirstOrDefault() is Guid rid)
                            matched = matched.Where(r => r.Id == rid);
                        else if (c.AttributeName == "baseentityname" && c.Values.FirstOrDefault() is string be)
                            matched = matched.Where(r => string.Equals(r.GetAttributeValue<string>("baseentityname"), be, StringComparison.OrdinalIgnoreCase));
                        else if (c.AttributeName == "matchingentityname" && c.Values.FirstOrDefault() is string me)
                            matched = matched.Where(r => string.Equals(r.GetAttributeValue<string>("matchingentityname"), me, StringComparison.OrdinalIgnoreCase));
                        else if (c.AttributeName == "statecode" && c.Values.FirstOrDefault() is int st)
                            matched = matched.Where(r => r.GetAttributeValue<OptionSetValue>("statecode")?.Value == st);
                    }
                    return new EntityCollection(matched.ToList());
                }

                if (qe.EntityName == "duplicaterulecondition")
                {
                    IEnumerable<Entity> matched = _conditions.Values;
                    foreach (var c in qe.Criteria.Conditions)
                    {
                        if (c.AttributeName == "regardingobjectid" && c.Values.FirstOrDefault() is Guid rid)
                            matched = matched.Where(cond => cond.GetAttributeValue<EntityReference>("regardingobjectid")?.Id == rid);
                    }
                    return new EntityCollection(matched.ToList());
                }
            }

            return new EntityCollection();
        };

        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = _metadata.Values.ToArray() }
            },
            RetrieveEntityRequest r => new RetrieveEntityResponse
            {
                Results =
                {
                    ["EntityMetadata"] = _metadata.TryGetValue(r.LogicalName, out var m)
                        ? m
                        : throw new InvalidOperationException($"Unknown entity '{r.LogicalName}'")
                }
            },
            MergeRequest => HandleUnexpectedMerge(),
            PublishDuplicateRuleRequest p => HandlePublishRule(p),
            UnpublishDuplicateRuleRequest u => HandleUnpublishRule(u),
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };
    }

    private OrganizationResponse HandleUnexpectedMerge()
    {
        _mergeCount++;
        return new MergeResponse();
    }

    private OrganizationResponse HandlePublishRule(PublishDuplicateRuleRequest req)
    {
        _publishRuleCount++;
        var jobId = Guid.NewGuid();
        _asyncOps[jobId] = new Entity("asyncoperation", jobId)
        {
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(30)
        };
        if (_rules.TryGetValue(req.DuplicateRuleId, out var rule))
        {
            rule["statecode"] = new OptionSetValue(1);
            rule["statuscode"] = new OptionSetValue(2);
        }
        return new PublishDuplicateRuleResponse { Results = { ["JobId"] = jobId } };
    }

    private OrganizationResponse HandleUnpublishRule(UnpublishDuplicateRuleRequest req)
    {
        _unpublishRuleCount++;
        if (_rules.TryGetValue(req.DuplicateRuleId, out var rule))
        {
            rule["statecode"] = new OptionSetValue(0);
            rule["statuscode"] = new OptionSetValue(0);
        }
        return new UnpublishDuplicateRuleResponse();
    }

    private ConnectionBundle MakeBundle(bool dryRun = false, bool bypassElicitation = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://dup-test.crm.dynamics.com"));
        return new ConnectionBundle("dev", _fake.Client, dryRun, null, _fake.Client, _fake.Client, connInfo, null, null, bypassElicitation: bypassElicitation);
    }

    private static JsonElement Structured(CallToolResult result)
    {
        var root = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        if (result.IsError == true)
        {
            if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.Object)
                return detail;
            if (root.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
                return details;
        }
        return root;
    }

    private static void SetProperty<T>(object target, string propertyName, T value)
    {
        var prop = target.GetType().GetProperty(propertyName)
            ?? throw new InvalidOperationException($"Property '{propertyName}' not found on {target.GetType().Name}.");
        prop.SetValue(target, value);
    }

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptConfirm(string field) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [field] = JsonSerializer.SerializeToElement(true)
            }
        });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> CancelConfirm() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "cancel" });

    private Entity SeedRule(Guid id, string name, string baseEntity, int stateCode, int statusCode)
    {
        var rule = new Entity("duplicaterule", id)
        {
            ["duplicateruleid"] = id,
            ["name"] = name,
            ["baseentityname"] = baseEntity,
            ["matchingentityname"] = baseEntity,
            ["iscasesensitive"] = false,
            ["excludeinactiverecords"] = true,
            ["statecode"] = new OptionSetValue(stateCode),
            ["statuscode"] = new OptionSetValue(statusCode)
        };
        _rules[id] = rule;
        return rule;
    }

    private Entity SeedCondition(Guid ruleId, string baseAttr, string matchAttr, int opCode, int? opParam = null)
    {
        var id = Guid.NewGuid();
        var cond = new Entity("duplicaterulecondition", id)
        {
            ["duplicateruleconditionid"] = id,
            ["regardingobjectid"] = new EntityReference("duplicaterule", ruleId),
            ["baseattributename"] = baseAttr,
            ["matchingattributename"] = matchAttr,
            ["operatorcode"] = new OptionSetValue(opCode),
            ["ignoreblankvalues"] = false
        };
        if (opParam.HasValue) cond["operatorparam"] = opParam.Value;
        _conditions[id] = cond;
        return cond;
    }

    private int TotalWrites => _createCount + _updateCount + _deleteCount + _mergeCount + _publishRuleCount + _unpublishRuleCount + _bulkDetectCount;

    // =========================================================================
    // L535.1 — DuplicateRuleOperations (manage_logic / duplicate_rule)
    // =========================================================================

    [TestMethod]
    public async Task DuplicateRule_Create_ValidRuleAndConditions_CreatesRuleAndConditionsAttachedByRegardingObjectId()
    {
        var payload = McpPayload.From(JsonNode.Parse("""
        {
            "description": "Detect duplicate accounts by email and name prefix",
            "exclude_inactive_records": true,
            "is_case_sensitive": false,
            "conditions": [
                { "base_attribute": "emailaddress1", "matching_attribute": "emailaddress1", "operator": "exact_match", "ignore_blank_values": true },
                { "base_attribute": "name", "matching_attribute": "name", "operator": "same_first_characters", "operator_param": 5 }
            ]
        }
        """)!.AsObject());

        var result = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "create", null, "Account Duplicate Rule", "account", payload, null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(3, _createCount, "Expected 1 rule + 2 conditions created.");
        Assert.AreEqual(1, _rules.Count);
        Assert.AreEqual(2, _conditions.Count);

        var json = Structured(result);
        var ruleId = json.GetProperty("ruleId").GetGuid();
        Assert.AreEqual("Unpublished", json.GetProperty("state").GetString());
        Assert.IsTrue(_conditions.Values.All(c => c.GetAttributeValue<EntityReference>("regardingobjectid")?.Id == ruleId));
    }

    [TestMethod]
    public async Task DuplicateRule_Create_InvalidOperatorParamOrColumnType_RejectsWithZeroWrites()
    {
        var invalidPayloads = new[]
        {
            // Unknown operator
            """{ "conditions": [ { "base_attribute": "name", "operator": "fuzzy_soundex" } ] }""",
            // Missing operator_param for same_first_characters
            """{ "conditions": [ { "base_attribute": "name", "operator": "same_first_characters" } ] }""",
            // Zero operator_param for same_last_characters
            """{ "conditions": [ { "base_attribute": "name", "operator": "same_last_characters", "operator_param": 0 } ] }""",
            // Forbidden operator_param for exact_match
            """{ "conditions": [ { "base_attribute": "name", "operator": "exact_match", "operator_param": 5 } ] }""",
            // Forbidden operator_param for same_date
            """{ "conditions": [ { "base_attribute": "createdon", "operator": "same_date", "operator_param": 3 } ] }""",
            // Column type mismatch: same_first_characters on DateTime
            """{ "conditions": [ { "base_attribute": "createdon", "operator": "same_first_characters", "operator_param": 4 } ] }""",
            // Column type mismatch: same_date on String
            """{ "conditions": [ { "base_attribute": "name", "operator": "same_date" } ] }"""
        };

        foreach (var raw in invalidPayloads)
        {
            var payload = McpPayload.From(JsonNode.Parse(raw)!.AsObject());
            var result = await DuplicateRuleOperations.RunAsync(
                MakeBundle(), "create", null, "Invalid Rule", "account", payload, null, CancellationToken.None);

            Assert.IsTrue(result.IsError == true, $"Expected error for payload: {raw}");
        }

        Assert.AreEqual(0, TotalWrites);
    }

    [TestMethod]
    public async Task DuplicateRule_Create_DryRun_PreviewsWithZeroWrites()
    {
        var payload = McpPayload.From(JsonNode.Parse("""
        {
            "conditions": [
                { "base_attribute": "emailaddress1", "operator": "exact_match" }
            ]
        }
        """)!.AsObject());

        var result = await DuplicateRuleOperations.RunAsync(
            MakeBundle(dryRun: true), "create", null, "DryRun Rule", "account", payload, null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "[DryRun]");
        Assert.AreEqual(0, TotalWrites);
    }

    [TestMethod]
    public async Task DuplicateRule_Update_BlockedWhenPublished_RequiresUnpublishFirstWithZeroWrites()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Published Account Rule", "account", stateCode: 1, statusCode: 2);
        SeedCondition(ruleId, "emailaddress1", "emailaddress1", 0);

        var payload = McpPayload.From(JsonNode.Parse("""{ "description": "Updated description" }""")!.AsObject());
        var result = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "update", ruleId.ToString("D"), null, null, payload, null, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "unpublish");
        Assert.AreEqual("blocked_published", Structured(result).GetProperty("status").GetString());
        Assert.AreEqual(0, TotalWrites);
    }

    [TestMethod]
    public async Task DuplicateRule_Update_UnpublishedRule_ReplacesConditionsCleanlyWithZeroOrphans()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Draft Account Rule", "account", stateCode: 0, statusCode: 0);
        SeedCondition(ruleId, "emailaddress1", "emailaddress1", 0);
        SeedCondition(ruleId, "name", "name", 1, 5);

        var payload = McpPayload.From(JsonNode.Parse("""
        {
            "description": "Updated draft",
            "conditions": [
                { "base_attribute": "name", "matching_attribute": "name", "operator": "same_first_characters_ignore_blank", "operator_param": 10 }
            ]
        }
        """)!.AsObject());

        var result = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "update", ruleId.ToString("D"), "Renamed Draft Rule", null, payload, null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _updateCount);
        Assert.AreEqual(2, _deleteCount, "Old 2 conditions must be deleted.");
        Assert.AreEqual(1, _createCount, "1 new condition must be created.");
        Assert.AreEqual(1, _conditions.Count, "No orphan conditions may remain.");
        Assert.AreEqual("Renamed Draft Rule", _rules[ruleId].GetAttributeValue<string>("name"));
        Assert.AreEqual(true, _conditions.Values.Single().GetAttributeValue<bool>("ignoreblankvalues"));
    }

    [TestMethod]
    public async Task DuplicateRule_Publish_TracksJobAndVerifiesPublishedActiveStatus()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Draft Account Rule", "account", stateCode: 0, statusCode: 0);
        SeedCondition(ruleId, "emailaddress1", "emailaddress1", 0);

        var result = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "publish", ruleId.ToString("D"), null, null, McpPayload.From(null), null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _publishRuleCount);
        var json = Structured(result);
        Assert.AreEqual("published", json.GetProperty("status").GetString());
        Assert.IsTrue(json.GetProperty("isActive").GetBoolean());
        Assert.IsTrue(json.GetProperty("published").GetBoolean());
        Assert.AreNotEqual(Guid.Empty, json.GetProperty("jobId").GetGuid());
    }

    [TestMethod]
    public async Task DuplicateRule_Publish_JobFailed_ReturnsErrorAndDoesNotClaimActive()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Failing Publish Rule", "account", stateCode: 0, statusCode: 0);
        SeedCondition(ruleId, "emailaddress1", "emailaddress1", 0);

        var failedJobId = Guid.NewGuid();
        _asyncOps[failedJobId] = new Entity("asyncoperation", failedJobId)
        {
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(31),
            ["errorcode"] = -2147220970,
            ["message"] = "Matchcode length exceeds 450 characters."
        };

        var prevExec = _fake.OnExecute!;
        _fake.OnExecute = req => req is PublishDuplicateRuleRequest
            ? new PublishDuplicateRuleResponse { Results = { ["JobId"] = failedJobId } }
            : prevExec(req);

        var result = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "publish", ruleId.ToString("D"), null, null, McpPayload.From(null), null, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        var json = Structured(result);
        Assert.AreEqual("publish_job_failed", json.GetProperty("status").GetString());
        Assert.IsFalse(json.GetProperty("isActive").GetBoolean());
        Assert.IsFalse(json.GetProperty("published").GetBoolean());
        StringAssert.Contains(result.GetText(), "Matchcode length exceeds 450 characters");
    }

    [TestMethod]
    public async Task DuplicateRule_Unpublish_ExecutesRequestAndVerifiesUnpublishedState()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Published Account Rule", "account", stateCode: 1, statusCode: 2);

        var result = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "unpublish", ruleId.ToString("D"), null, null, McpPayload.From(null), null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _unpublishRuleCount);
        var json = Structured(result);
        Assert.AreEqual("unpublished", json.GetProperty("status").GetString());
        Assert.IsTrue(json.GetProperty("unpublished").GetBoolean());
    }

    [TestMethod]
    public async Task DuplicateRule_Delete_BlockedWhenPublished_ZeroWrites()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Published Rule", "account", stateCode: 1, statusCode: 2);
        SeedCondition(ruleId, "emailaddress1", "emailaddress1", 0);

        var result = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "delete", ruleId.ToString("D"), null, null, McpPayload.From(null),
            AcceptConfirm("confirmDeleteDuplicateRule"), CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("blocked_published", Structured(result).GetProperty("status").GetString());
        Assert.AreEqual(0, TotalWrites);
    }

    [TestMethod]
    public async Task DuplicateRule_Delete_DryRunAndCancelledConfirmation_ZeroWrites()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Draft Rule", "account", stateCode: 0, statusCode: 0);
        SeedCondition(ruleId, "emailaddress1", "emailaddress1", 0);

        var dryResult = await DuplicateRuleOperations.RunAsync(
            MakeBundle(dryRun: true), "delete", ruleId.ToString("D"), null, null, McpPayload.From(null),
            null, CancellationToken.None);
        Assert.IsFalse(dryResult.IsError == true, dryResult.GetText());
        StringAssert.Contains(dryResult.GetText(), "[DryRun]");
        Assert.AreEqual(0, TotalWrites);

        var cancelResult = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "delete", ruleId.ToString("D"), null, null, McpPayload.From(null),
            CancelConfirm(), CancellationToken.None);
        Assert.AreEqual(0, TotalWrites);
        Assert.IsTrue(_rules.ContainsKey(ruleId));
        Assert.AreEqual(1, _conditions.Count);
    }

    [TestMethod]
    public async Task DuplicateRule_Delete_UnpublishedRule_DeletesConditionsAndRuleWithZeroOrphans()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Draft Rule To Delete", "account", stateCode: 0, statusCode: 0);
        SeedCondition(ruleId, "emailaddress1", "emailaddress1", 0);
        SeedCondition(ruleId, "name", "name", 1, 5);

        var result = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "delete", ruleId.ToString("D"), null, null, McpPayload.From(null),
            AcceptConfirm("confirmDeleteDuplicateRule"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(3, _deleteCount, "2 conditions + 1 rule must be deleted.");
        Assert.AreEqual(0, _rules.Count);
        Assert.AreEqual(0, _conditions.Count);

        var json = Structured(result);
        Assert.IsTrue(json.GetProperty("deleted").GetBoolean());
        Assert.AreEqual(2, json.GetProperty("deletedConditionCount").GetInt32());
        Assert.AreEqual(0, json.GetProperty("remainingOrphanConditions").GetInt32());
    }

    [TestMethod]
    public async Task DuplicateRule_ListAndDetail_ReturnsRulesAndConditions()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Account Email Rule", "account", stateCode: 1, statusCode: 2);
        SeedCondition(ruleId, "emailaddress1", "emailaddress1", 0);

        var listResult = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "list", null, null, "account",
            McpPayload.From(JsonNode.Parse("""{ "status": "published" }""")!.AsObject()),
            null, CancellationToken.None);
        Assert.IsFalse(listResult.IsError == true, listResult.GetText());
        Assert.AreEqual(1, Structured(listResult).GetProperty("totalCount").GetInt32());

        var detailResult = await DuplicateRuleOperations.RunAsync(
            MakeBundle(), "detail", ruleId.ToString("D"), null, null, McpPayload.From(null),
            null, CancellationToken.None);
        Assert.IsFalse(detailResult.IsError == true, detailResult.GetText());
        Assert.AreEqual(1, Structured(detailResult).GetProperty("conditions").GetArrayLength());
    }

    // =========================================================================
    // L535.2 — DuplicateDetectionOperations (manage_data / duplicates)
    // =========================================================================

    [TestMethod]
    public async Task Duplicates_Retrieve_FindsDuplicateRecordWithZeroSourceWrites()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Account Email Rule", "account", stateCode: 1, statusCode: 2);

        var a1Id = Guid.NewGuid();
        var a2Id = Guid.NewGuid();

        var prevRetrieve = _fake.OnRetrieve!;
        _fake.OnRetrieve = (entity, id, cols) =>
        {
            if (entity == "account" && id == a1Id)
                return new Entity("account", a1Id) { ["name"] = "Contoso Ltd", ["emailaddress1"] = "info@contoso.com" };
            return prevRetrieve(entity, id, cols);
        };

        var prevExec = _fake.OnExecute!;
        _fake.OnExecute = req =>
        {
            if (req is RetrieveDuplicatesRequest rd)
            {
                Assert.AreEqual("account", rd.MatchingEntityName);
                Assert.AreEqual(a1Id, rd.BusinessEntity.Id);
                return new RetrieveDuplicatesResponse
                {
                    Results =
                    {
                        ["DuplicateCollection"] = new EntityCollection([
                            new Entity("account", a2Id) { ["name"] = "Contoso Limited", ["emailaddress1"] = "info@contoso.com" }
                        ])
                        {
                            TotalRecordCount = 1,
                            MoreRecords = false
                        }
                    }
                };
            }
            return prevExec(req);
        };

        var result = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "retrieve", "account", a1Id.ToString("D"), McpPayload.From(null), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.AreEqual(1, json.GetProperty("count").GetInt32());
        Assert.IsFalse(json.GetProperty("sourceModified").GetBoolean());
        Assert.AreEqual(a2Id, json.GetProperty("duplicates")[0].GetProperty("id").GetGuid());
        Assert.AreEqual(0, TotalWrites, "RetrieveDuplicates must never write, merge, or delete source records.");
    }

    [TestMethod]
    public async Task Duplicates_Retrieve_ZeroDuplicates_ReturnsEmptyListCleanly()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Account Email Rule", "account", stateCode: 1, statusCode: 2);

        var prevExec = _fake.OnExecute!;
        _fake.OnExecute = req => req is RetrieveDuplicatesRequest
            ? new RetrieveDuplicatesResponse
            {
                Results = { ["DuplicateCollection"] = new EntityCollection { TotalRecordCount = 0, MoreRecords = false } }
            }
            : prevExec(req);

        var payload = McpPayload.From(JsonNode.Parse("""
        {
            "fields_json": { "name": "Unique Corp", "emailaddress1": "unique@example.com" }
        }
        """)!.AsObject());

        var result = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "retrieve", "account", null, payload, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.AreEqual(0, json.GetProperty("count").GetInt32());
        Assert.AreEqual(0, json.GetProperty("duplicates").GetArrayLength());
        Assert.IsFalse(json.GetProperty("moreRecords").GetBoolean());
        Assert.AreEqual(0, TotalWrites);
    }

    [TestMethod]
    public async Task Duplicates_Retrieve_UnpublishedRuleOnly_ReturnsNoPublishedRuleError()
    {
        var ruleId = Guid.NewGuid();
        SeedRule(ruleId, "Unpublished Rule", "account", stateCode: 0, statusCode: 0);

        var payload = McpPayload.From(JsonNode.Parse("""{ "fields_json": { "name": "Contoso" } }""")!.AsObject());
        var result = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "retrieve", "account", null, payload, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        var json = Structured(result);
        Assert.AreEqual("no_published_rule", json.GetProperty("status").GetString());
        Assert.AreEqual(1, json.GetProperty("unpublishedRuleCount").GetInt32());
        Assert.AreEqual(0, TotalWrites);
    }

    [TestMethod]
    public async Task Duplicates_Retrieve_OrgOrTableDisabled_BlockedWithZeroWrites()
    {
        SeedRule(Guid.NewGuid(), "Published Rule", "account", stateCode: 1, statusCode: 2);
        var payload = McpPayload.From(JsonNode.Parse("""{ "fields_json": { "name": "Contoso" } }""")!.AsObject());

        // Org-level disabled
        _orgDupDetectionEnabled = false;
        var orgResult = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "retrieve", "account", null, payload, CancellationToken.None);
        Assert.IsTrue(orgResult.IsError == true);
        StringAssert.Contains(orgResult.GetText(), "organization");

        // Table-level disabled
        _orgDupDetectionEnabled = true;
        SeedDefaultAccountMetadata(dupDetectionEnabled: false);
        var tableResult = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "retrieve", "account", null, payload, CancellationToken.None);
        Assert.IsTrue(tableResult.IsError == true);
        StringAssert.Contains(tableResult.GetText(), "account");

        Assert.AreEqual(0, TotalWrites);
    }

    [TestMethod]
    public async Task Duplicates_BulkDetect_SubmitsJobAndDryRunPerformsZeroWrites()
    {
        SeedRule(Guid.NewGuid(), "Account Rule", "account", stateCode: 1, statusCode: 2);

        var expectedJobId = Guid.NewGuid();
        BulkDetectDuplicatesRequest? capturedReq = null;
        var prevExec = _fake.OnExecute!;
        _fake.OnExecute = req =>
        {
            if (req is BulkDetectDuplicatesRequest bd)
            {
                _bulkDetectCount++;
                capturedReq = bd;
                return new BulkDetectDuplicatesResponse { Results = { ["JobId"] = expectedJobId } };
            }
            return prevExec(req);
        };

        var payload = McpPayload.From(JsonNode.Parse("""
        {
            "job_name": "Nightly Account Duplicate Scan",
            "fetchxml": "<fetch><entity name='account'><attribute name='accountid'/></entity></fetch>",
            "send_email": false
        }
        """)!.AsObject());

        // Dry-run first: 0 writes
        var dryResult = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(dryRun: true), "bulk_detect", "account", null, payload, CancellationToken.None);
        Assert.IsFalse(dryResult.IsError == true, dryResult.GetText());
        StringAssert.Contains(dryResult.GetText(), "[DryRun]");
        Assert.AreEqual(0, TotalWrites);

        // Live execution
        var liveResult = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "bulk_detect", "account", null, payload, CancellationToken.None);
        Assert.IsFalse(liveResult.IsError == true, liveResult.GetText());
        Assert.AreEqual(1, _bulkDetectCount);
        Assert.IsNotNull(capturedReq);
        Assert.AreEqual("Nightly Account Duplicate Scan", capturedReq.JobName);
        Assert.IsInstanceOfType<FetchExpression>(capturedReq.Query);

        var json = Structured(liveResult);
        Assert.AreEqual(expectedJobId, json.GetProperty("jobId").GetGuid());
        Assert.IsFalse(json.GetProperty("sourceModified").GetBoolean());
    }

    [TestMethod]
    public async Task Duplicates_Results_MultiPagePagination_ReturnsAllPagesWithoutModifyingSource()
    {
        var jobId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var a2 = Guid.NewGuid();
        var a3 = Guid.NewGuid();
        var a4 = Guid.NewGuid();

        _asyncOps[jobId] = new Entity("asyncoperation", jobId)
        {
            ["name"] = "Multi-page Scan",
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(30)
        };

        var prevRm = _fake.OnRetrieveMultiple!;
        _fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "duplicaterecord")
            {
                if (qe.PageInfo.PageNumber == 1)
                {
                    return new EntityCollection([
                        new Entity("duplicaterecord", Guid.NewGuid())
                        {
                            ["baserecordid"] = new EntityReference("account", a1) { Name = "A1" },
                            ["duplicaterecordid"] = new EntityReference("account", a2) { Name = "A2" },
                            ["duplicateruleid"] = new EntityReference("duplicaterule", ruleId)
                        }
                    ])
                    {
                        MoreRecords = true,
                        PagingCookie = "<cookie page=\"1\" />",
                        TotalRecordCount = 2
                    };
                }

                Assert.AreEqual(2, qe.PageInfo.PageNumber);
                Assert.AreEqual("<cookie page=\"1\" />", qe.PageInfo.PagingCookie);
                return new EntityCollection([
                    new Entity("duplicaterecord", Guid.NewGuid())
                    {
                        ["baserecordid"] = new EntityReference("account", a3) { Name = "A3" },
                        ["duplicaterecordid"] = new EntityReference("account", a4) { Name = "A4" },
                        ["duplicateruleid"] = new EntityReference("duplicaterule", ruleId)
                    }
                ])
                {
                    MoreRecords = false,
                    TotalRecordCount = 2
                };
            }
            return prevRm(query);
        };

        var page1 = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "results", null, jobId.ToString("D"),
            McpPayload.From(JsonNode.Parse("""{ "page": 1, "max_records": 1 }""")!.AsObject()),
            CancellationToken.None);

        Assert.IsFalse(page1.IsError == true, page1.GetText());
        var p1Json = Structured(page1);
        Assert.AreEqual(1, p1Json.GetProperty("count").GetInt32());
        Assert.IsTrue(p1Json.GetProperty("moreRecords").GetBoolean());
        var nextCursor = p1Json.GetProperty("nextCursor").GetString();
        Assert.AreEqual("<cookie page=\"1\" />", nextCursor);
        Assert.AreEqual(a1, p1Json.GetProperty("pairs")[0].GetProperty("baseRecordId").GetGuid());
        Assert.AreEqual(a2, p1Json.GetProperty("pairs")[0].GetProperty("duplicateRecordId").GetGuid());

        var page2 = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "results", null, null,
            McpPayload.From(new JsonObject
            {
                ["job_id"] = jobId.ToString("D"),
                ["page"] = 2,
                ["max_records"] = 1,
                ["cursor"] = nextCursor
            }),
            CancellationToken.None);

        Assert.IsFalse(page2.IsError == true, page2.GetText());
        var p2Json = Structured(page2);
        Assert.AreEqual(1, p2Json.GetProperty("count").GetInt32());
        Assert.IsFalse(p2Json.GetProperty("moreRecords").GetBoolean());
        Assert.AreEqual(a3, p2Json.GetProperty("pairs")[0].GetProperty("baseRecordId").GetGuid());
        Assert.AreEqual(a4, p2Json.GetProperty("pairs")[0].GetProperty("duplicateRecordId").GetGuid());
        Assert.AreEqual(0, TotalWrites);
    }

    [TestMethod]
    public async Task Duplicates_Results_JobFailed_ReturnsErrorWithJobDetails()
    {
        var jobId = Guid.NewGuid();
        _asyncOps[jobId] = new Entity("asyncoperation", jobId)
        {
            ["name"] = "Failed Scan",
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(31),
            ["errorcode"] = -2147220970,
            ["message"] = "Duplicate detection job failed due to SQL timeout."
        };

        var result = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "results", null, jobId.ToString("D"), McpPayload.From(null), CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        var json = Structured(result);
        Assert.AreEqual("job_failed", json.GetProperty("status").GetString());
        Assert.AreEqual("Failed", json.GetProperty("jobStatus").GetString());
        StringAssert.Contains(result.GetText(), "SQL timeout");
        Assert.AreEqual(0, TotalWrites);
    }

    [TestMethod]
    public async Task Duplicates_Results_J1DetectsA1AndA2Pair_ReturnsExactPairWithZeroMergeOrDeleteOnSourceRecords()
    {
        // Spec mock scenario: J1 detects A1 and A2 as duplicates -> return exact pair, never merge or delete either.
        var j1 = Guid.NewGuid();
        var r1 = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var a2 = Guid.NewGuid();

        _asyncOps[j1] = new Entity("asyncoperation", j1)
        {
            ["name"] = "J1",
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(30)
        };

        var prevRm = _fake.OnRetrieveMultiple!;
        _fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "duplicaterecord")
            {
                return new EntityCollection([
                    new Entity("duplicaterecord", Guid.NewGuid())
                    {
                        ["asyncoperationid"] = new EntityReference("asyncoperation", j1),
                        ["baserecordid"] = new EntityReference("account", a1) { Name = "A1" },
                        ["duplicaterecordid"] = new EntityReference("account", a2) { Name = "A2" },
                        ["duplicateruleid"] = new EntityReference("duplicaterule", r1) { Name = "R1" }
                    }
                ])
                {
                    MoreRecords = false,
                    TotalRecordCount = 1
                };
            }
            return prevRm(query);
        };

        var result = await DuplicateDetectionOperations.RunAsync(
            MakeBundle(), "results", null, j1.ToString("D"), McpPayload.From(null), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.AreEqual(j1, json.GetProperty("jobId").GetGuid());
        Assert.AreEqual(1, json.GetProperty("count").GetInt32());
        Assert.IsFalse(json.GetProperty("sourceModified").GetBoolean());

        var pair = json.GetProperty("pairs")[0];
        Assert.AreEqual(a1, pair.GetProperty("baseRecordId").GetGuid());
        Assert.AreEqual(a2, pair.GetProperty("duplicateRecordId").GetGuid());
        Assert.AreEqual(r1, pair.GetProperty("duplicateRuleId").GetGuid());

        // Strict guarantee: 0 merge, 0 delete, 0 update, 0 create on source records
        Assert.AreEqual(0, _mergeCount);
        Assert.AreEqual(0, _deleteCount);
        Assert.AreEqual(0, _updateCount);
        Assert.AreEqual(0, _createCount);
    }
}
