#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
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
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageTable;

[TestClass]
public sealed class ManageTableToolTests_Step7A
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _entities = null!;
    private CreateEntityRequest? _capturedCreate;
    private UpdateEntityRequest? _capturedUpdate;
    private Guid _createdEntityId;
    private int _writeCount;
    private Action<EntityMetadata, CreateEntityRequest>? _onCreateReadback;
    private Action<EntityMetadata, UpdateEntityRequest>? _onApplyUpdate;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _entities = new List<EntityMetadata>();
        _capturedCreate = null;
        _capturedUpdate = null;
        _createdEntityId = Guid.NewGuid();
        _writeCount = 0;
        _onCreateReadback = null;
        _onApplyUpdate = null;

        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = _entities.ToArray() }
            },
            RetrieveEntityRequest r => HandleRetrieveEntity(r),
            RetrieveAttributeRequest when _capturedCreate != null => new RetrieveAttributeResponse
            {
                Results = { ["AttributeMetadata"] = _capturedCreate.PrimaryAttribute }
            },
            CreateEntityRequest c => HandleCreateEntity(c),
            UpdateEntityRequest u => HandleUpdateEntity(u),
            PublishXmlRequest => new PublishXmlResponse(),
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        _fake.OnRetrieveMultiple = query => query switch
        {
            FetchExpression fetch when fetch.Query.Contains("systemuserroles") =>
                new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]),
            QueryExpression { EntityName: "organization" } =>
                new EntityCollection([new Entity("organization") { ["languagecode"] = 1033 }]),
            QueryExpression { EntityName: "solution" } =>
                new EntityCollection([new Entity("solution", Guid.NewGuid())
                {
                    ["uniquename"] = "DevKitSolution",
                    ["friendlyname"] = "DevKit Solution",
                    ["ismanaged"] = false,
                    ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
                }]),
            _ => new EntityCollection()
        };

        _fake.OnRetrieve = (entityName, id, _) => entityName == "publisher"
            ? new Entity("publisher", id) { ["customizationprefix"] = "dk" }
            : new Entity(entityName, id);
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private OrganizationResponse HandleCreateEntity(CreateEntityRequest c)
    {
        _writeCount++;
        _capturedCreate = c;
        return new CreateEntityResponse { Results = { ["EntityId"] = _createdEntityId } };
    }

    private OrganizationResponse HandleRetrieveEntity(RetrieveEntityRequest r)
    {
        if (_capturedCreate != null &&
            string.Equals(_capturedCreate.Entity.LogicalName, r.LogicalName, StringComparison.OrdinalIgnoreCase))
        {
            var created = TestMetadata.Entity(_capturedCreate.Entity.LogicalName, "Created");
            created.MetadataId = _createdEntityId;
            created.IsActivity = _capturedCreate.Entity.IsActivity;
            created.ActivityTypeMask = _capturedCreate.Entity.ActivityTypeMask;
            created.EntityColor = _capturedCreate.Entity.EntityColor;
            if (_capturedCreate.Entity.IsActivity == true)
            {
                created.HasNotes = true;
                created.HasFeedback = true;
                created.IsConnectionsEnabled = new BooleanManagedProperty(true);
                created.IsValidForQueue = new BooleanManagedProperty(true);
            }
            _onCreateReadback?.Invoke(created, _capturedCreate);
            return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = created } };
        }

        var existing = _entities.FirstOrDefault(e =>
            string.Equals(e.LogicalName, r.LogicalName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Unknown entity '{r.LogicalName}'");
        return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = existing } };
    }

    private OrganizationResponse HandleUpdateEntity(UpdateEntityRequest u)
    {
        _writeCount++;
        _capturedUpdate = u;
        var target = _entities.FirstOrDefault(e =>
            string.Equals(e.LogicalName, u.Entity.LogicalName, StringComparison.OrdinalIgnoreCase));
        if (target != null)
        {
            if (_onApplyUpdate != null)
            {
                _onApplyUpdate(target, u);
            }
            else
            {
                if (u.Entity.EntityColor != null)
                    target.EntityColor = u.Entity.EntityColor;
                if (u.Entity.Description != null)
                    target.Description = u.Entity.Description;
                if (u.Entity.DisplayName != null)
                    target.DisplayName = u.Entity.DisplayName;
            }
        }
        return new UpdateEntityResponse();
    }

    private ConnectionBundle CreateConnection(bool dryRun = false)
    {
        var info = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => info.ConnectedOrgUri).Returns(new Uri("https://step7a.example.invalid"));
        return new ConnectionBundle("step7a", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
            info, null, new MetadataService(_fake.Client), bypassElicitation: false)
        {
            EnvAlias = "sandbox"
        };
    }

    private ManageTableTool NewTableTool(bool dryRun = false, bool acceptActivityConfirmation = true)
    {
        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun))
        {
            Connection = CreateConnection(dryRun),
            AskUser = acceptActivityConfirmation
                ? (_, _) => Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        ["confirmCreateActivityTable"] = JsonDocument.Parse("true").RootElement
                    }
                })
                : null
        };
        return tool;
    }

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    // ── L214.1: ActivityTypeMask ──────────────────────────────────────────────

    [TestMethod]
    public async Task Create_Activity_WithActivityTypeMask_0_SetsMaskAndReadsBackZero()
    {
        var tool = NewTableTool();
        tool.ActivityTypeMask = 0;

        var result = await tool.ManageTableAsync(
            display_name: "Visit",
            display_collection_name: "Visits",
            solution_name: "DevKitSolution",
            table_type: "Activity");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.IsNotNull(_capturedCreate);
        Assert.AreEqual(true, _capturedCreate.Entity.IsActivity);
        Assert.AreEqual(0, _capturedCreate.Entity.ActivityTypeMask);

        var json = Structured(result);
        Assert.AreEqual("created", json.GetProperty("status").GetString());
        Assert.AreEqual(0, json.GetProperty("activityTypeMask").GetInt32());
    }

    [TestMethod]
    public async Task Create_Activity_WithActivityTypeMask_Omitted_DefaultsToOneAndReadsBackOne()
    {
        var tool = NewTableTool();

        var result = await tool.ManageTableAsync(
            display_name: "Visit",
            display_collection_name: "Visits",
            solution_name: "DevKitSolution",
            table_type: "Activity");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.IsNotNull(_capturedCreate);
        Assert.AreEqual(1, _capturedCreate.Entity.ActivityTypeMask);

        var json = Structured(result);
        Assert.AreEqual(1, json.GetProperty("activityTypeMask").GetInt32());
    }

    [TestMethod]
    public async Task Create_Activity_WithActivityTypeMask_1_Explicit_SetsMaskAndReadsBackOne()
    {
        var tool = NewTableTool();
        tool.ActivityTypeMask = 1;

        var result = await tool.ManageTableAsync(
            display_name: "Visit",
            display_collection_name: "Visits",
            solution_name: "DevKitSolution",
            table_type: "Activity");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.IsNotNull(_capturedCreate);
        Assert.AreEqual(1, _capturedCreate.Entity.ActivityTypeMask);

        var json = Structured(result);
        Assert.AreEqual(1, json.GetProperty("activityTypeMask").GetInt32());
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(2)]
    [DataRow(99)]
    public async Task Create_Activity_WithInvalidActivityTypeMask_BlockedWithZeroWrites(int invalidMask)
    {
        var tool = NewTableTool();
        tool.ActivityTypeMask = invalidMask;

        var result = await tool.ManageTableAsync(
            display_name: "Visit",
            display_collection_name: "Visits",
            solution_name: "DevKitSolution",
            table_type: "Activity");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "activity_type_mask");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Standard")]
    [DataRow("Elastic")]
    [DataRow("Virtual")]
    public async Task Create_NonActivityTable_WithActivityTypeMask_BlockedWithZeroWrites(string tableType)
    {
        var tool = NewTableTool();
        tool.ActivityTypeMask = 1;

        var result = await tool.ManageTableAsync(
            display_name: "Widget",
            display_collection_name: "Widgets",
            solution_name: "DevKitSolution",
            table_type: tableType);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "activity_type_mask");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Update_ActivityTable_WithActivityTypeMask_RejectedWithZeroWrites()
    {
        var visit = TestMetadata.Entity("new_visit", "Visit");
        visit.IsActivity = true;
        visit.ActivityTypeMask = 1;
        _entities.Add(visit);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            ActivityTypeMask = 0
        };

        var result = await tool.ManageTableAsync(logical_name: "new_visit");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "ActivityTypeMask can only be set at create time");
        StringAssert.Contains(result.GetText(), "SDK exposes a setter");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Create_Activity_DryRun_WithActivityTypeMaskAndEntityColor_ZeroWrites()
    {
        var tool = NewTableTool(dryRun: true);
        tool.ActivityTypeMask = 0;
        tool.EntityColor = "#005A9C";

        var result = await tool.ManageTableAsync(
            display_name: "Visit",
            display_collection_name: "Visits",
            solution_name: "DevKitSolution",
            table_type: "Activity");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, _writeCount);
        var json = Structured(result);
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        Assert.AreEqual(0, json.GetProperty("activityTypeMask").GetInt32());
        Assert.AreEqual("#005A9C", json.GetProperty("entityColor").GetString());
    }

    // ── L216.1: EntityColor ───────────────────────────────────────────────────

    [TestMethod]
    public async Task Create_StandardTable_WithValidEntityColor_PreservesLeadingZerosAndReadsBack()
    {
        var tool = NewTableTool();
        tool.EntityColor = "#005A9C";

        var result = await tool.ManageTableAsync(
            display_name: "Invoice",
            display_collection_name: "Invoices",
            solution_name: "DevKitSolution");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.IsNotNull(_capturedCreate);
        Assert.AreEqual("#005A9C", _capturedCreate.Entity.EntityColor);

        var json = Structured(result);
        Assert.AreEqual("#005A9C", json.GetProperty("entityColor").GetString());
        Assert.IsFalse(json.TryGetProperty("warnings", out _));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("005A9C")]
    [DataRow("#123")]
    [DataRow("#GGGGGG")]
    public async Task Create_StandardTable_WithInvalidOrExplicitNullEntityColor_BlockedWithZeroWrites(string? invalidColor)
    {
        var tool = NewTableTool();
        tool.HasEntityColor = true;
        tool.EntityColor = invalidColor;

        var result = await tool.ManageTableAsync(
            display_name: "Invoice",
            display_collection_name: "Invoices",
            solution_name: "DevKitSolution");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Invalid entity_color");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Create_StandardTable_WhenServerReturnsNullEntityColor_WarnsWithoutMisreporting()
    {
        _onCreateReadback = (created, _) => created.EntityColor = null;

        var tool = NewTableTool();
        tool.EntityColor = "#005A9C";

        var result = await tool.ManageTableAsync(
            display_name: "Invoice",
            display_collection_name: "Invoices",
            solution_name: "DevKitSolution");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.IsFalse(json.TryGetProperty("entityColor", out _), "Null readback should not report requested color as persisted.");
        var warnings = json.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.IsTrue(warnings.Any(w => w != null && w.Contains("did not persist EntityColor='#005A9C'", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task Update_EntityColor_OnActivityTable_PreservesActivityTypeMaskAndOtherFields()
    {
        var visit = TestMetadata.Entity("new_visit", "Visit");
        visit.IsActivity = true;
        visit.ActivityTypeMask = 1;
        visit.EntityColor = "#005088";
        _entities.Add(visit);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            HasEntityColor = true,
            EntityColor = "#005A9C"
        };

        var result = await tool.ManageTableAsync(logical_name: "new_visit");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.IsNotNull(_capturedUpdate);
        Assert.AreEqual("#005A9C", _capturedUpdate.Entity.EntityColor);
        Assert.IsNull(_capturedUpdate.Entity.ActivityTypeMask, "ActivityTypeMask must remain untouched on update.");
        Assert.IsNull(_capturedUpdate.Entity.DisplayName, "Unrelated fields must remain untouched on update.");

        var json = Structured(result);
        Assert.AreEqual("updated", json.GetProperty("status").GetString());
        Assert.AreEqual("#005A9C", json.GetProperty("entityColor").GetString());
        Assert.AreEqual(1, json.GetProperty("activityTypeMask").GetInt32());
        var colorChange = json.GetProperty("changes").GetProperty("entityColor");
        Assert.AreEqual("#005088", colorChange.GetProperty("oldValue").GetString());
        Assert.AreEqual("#005A9C", colorChange.GetProperty("newValue").GetString());
    }

    [TestMethod]
    public async Task Update_EntityColor_Omitted_DoesNotTouchExistingColor()
    {
        var contact = TestMetadata.Entity("contact", "Contact");
        contact.EntityColor = "#005088";
        _entities.Add(contact);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update"
        };

        var result = await tool.ManageTableAsync(logical_name: "contact", description: "Updated description");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.IsNotNull(_capturedUpdate);
        Assert.IsNull(_capturedUpdate.Entity.EntityColor);
        Assert.AreEqual("#005088", contact.EntityColor);
    }

    [TestMethod]
    public async Task Update_EntityColor_CaseInsensitiveMatch_ReportsNoChangesWithZeroWrites()
    {
        var visit = TestMetadata.Entity("new_visit", "Visit");
        visit.EntityColor = "#005a9c";
        _entities.Add(visit);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            HasEntityColor = true,
            EntityColor = "#005A9C"
        };

        var result = await tool.ManageTableAsync(logical_name: "new_visit");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, _writeCount);
        var json = Structured(result);
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        Assert.AreEqual("#005a9c", json.GetProperty("entityColor").GetString());
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("005A9C")]
    [DataRow("#123")]
    [DataRow("#005A9C00")]
    [DataRow("#GGGGGG")]
    [DataRow("blue")]
    public async Task Update_EntityColor_InvalidOrExplicitNull_BlockedWithZeroWrites(string? invalidColor)
    {
        var account = TestMetadata.Entity("account", "Account");
        account.EntityColor = "#794300";
        _entities.Add(account);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            HasEntityColor = true,
            EntityColor = invalidColor
        };

        var result = await tool.ManageTableAsync(logical_name: "account");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Invalid entity_color");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Update_EntityColor_WhenServerDoesNotPersist_EmitsWarningAndActualReadback()
    {
        var invoice = TestMetadata.Entity("devkit_invoice", "Invoice");
        invoice.EntityColor = null;
        _entities.Add(invoice);
        _onApplyUpdate = (_, _) => { /* simulate server ignoring EntityColor */ };

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            HasEntityColor = true,
            EntityColor = "#005A9C"
        };

        var result = await tool.ManageTableAsync(logical_name: "devkit_invoice");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        var json = Structured(result);
        Assert.IsFalse(json.TryGetProperty("entityColor", out _));
        var warnings = json.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.IsTrue(warnings.Any(w => w != null && w.Contains("readback=null", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task Update_EntityColor_DryRun_ReportsDiffWithZeroWrites()
    {
        var account = TestMetadata.Entity("account", "Account");
        account.EntityColor = "#794300";
        _entities.Add(account);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(true))
        {
            RequestedAction = "update",
            HasEntityColor = true,
            EntityColor = "#005A9C"
        };

        var result = await tool.ManageTableAsync(logical_name: "account");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, _writeCount);
        var json = Structured(result);
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        Assert.AreEqual("#005A9C", json.GetProperty("entityColor").GetString());
        Assert.AreEqual("#794300", json.GetProperty("changes").GetProperty("entityColor").GetProperty("oldValue").GetString());
    }

    // ── L214.2: Elastic TTL & Partition (record scope, NOT table scope) ───────

    [TestMethod]
    public async Task ElasticRecord_Create_WithTtlInSecondsAndPartitionIdAlias_WritesRowSystemAttributes()
    {
        var elasticTable = TestMetadata.Entity("new_telemetry", "Telemetry",
            TestMetadata.String("new_name", "Name"));
        elasticTable.TableType = "Elastic";
        _entities.Add(elasticTable);

        var createdEntities = new List<Entity>();
        _fake.OnCreate = entity =>
        {
            _writeCount++;
            createdEntities.Add(entity);
            return Guid.NewGuid();
        };

        var recordTool = new ManageRecordTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false));

        var r1 = await recordTool.manage_record_async(
            action: "create",
            entity_name: "new_telemetry",
            fields_json: "{\"new_name\":\"Sensor A\",\"ttlinseconds\":3600,\"partition_id\":\"p-east\"}");

        var r2 = await recordTool.manage_record_async(
            action: "create",
            entity_name: "new_telemetry",
            fields_json: "{\"new_name\":\"Sensor B\",\"ttlinseconds\":7200}",
            partition_id: "p-west");

        Assert.IsFalse(r1.IsError == true, r1.GetText());
        Assert.IsFalse(r2.IsError == true, r2.GetText());
        Assert.AreEqual(2, _writeCount);

        Assert.AreEqual(3600, createdEntities[0]["ttlinseconds"]);
        Assert.AreEqual("p-east", createdEntities[0]["partitionid"]);
        Assert.IsFalse(createdEntities[0].Contains("partition_id"), "partition_id must only be an input alias, never written as attribute.");

        Assert.AreEqual(7200, createdEntities[1]["ttlinseconds"]);
        Assert.AreEqual("p-west", createdEntities[1]["partitionid"]);

        Assert.AreEqual("p-east", Structured(r1).GetProperty("partitionId").GetString());
        Assert.AreEqual("p-west", Structured(r2).GetProperty("partitionId").GetString());
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-60)]
    public async Task ElasticRecord_Create_NonPositiveTtlInSeconds_BlockedWithZeroWrites(int invalidTtl)
    {
        var elasticTable = TestMetadata.Entity("new_telemetry", "Telemetry",
            TestMetadata.String("new_name", "Name"));
        elasticTable.TableType = "Elastic";
        _entities.Add(elasticTable);

        _fake.OnCreate = _ => { _writeCount++; return Guid.NewGuid(); };

        var recordTool = new ManageRecordTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false));
        var result = await recordTool.manage_record_async(
            action: "create",
            entity_name: "new_telemetry",
            fields_json: $"{{\"new_name\":\"Sensor\",\"ttlinseconds\":{invalidTtl}}}");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "ttlinseconds");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task ElasticRecord_Create_OnStandardTable_WithTtlOrPartition_BlockedWithZeroWrites()
    {
        var standardTable = TestMetadata.Entity("account", "Account",
            TestMetadata.String("name", "Name"));
        standardTable.TableType = "Standard";
        _entities.Add(standardTable);

        _fake.OnCreate = _ => { _writeCount++; return Guid.NewGuid(); };

        var recordTool = new ManageRecordTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false));
        var result = await recordTool.manage_record_async(
            action: "create",
            entity_name: "account",
            fields_json: "{\"name\":\"Contoso\",\"ttlinseconds\":300,\"partition_id\":\"p1\"}");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Elastic");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task ElasticRecord_Create_ConflictingPartitionValues_BlockedWithZeroWrites()
    {
        var elasticTable = TestMetadata.Entity("new_telemetry", "Telemetry",
            TestMetadata.String("new_name", "Name"));
        elasticTable.TableType = "Elastic";
        _entities.Add(elasticTable);

        _fake.OnCreate = _ => { _writeCount++; return Guid.NewGuid(); };

        var recordTool = new ManageRecordTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false));
        var result = await recordTool.manage_record_async(
            action: "create",
            entity_name: "new_telemetry",
            fields_json: "{\"new_name\":\"Sensor\",\"partitionid\":\"p-east\"}",
            partition_id: "p-west");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Conflicting partition values");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task ElasticRecord_Read_OnStandardTable_WithPartitionId_Blocked()
    {
        var standardTable = TestMetadata.Entity("account", "Account",
            TestMetadata.String("name", "Name"));
        standardTable.TableType = "Standard";
        _entities.Add(standardTable);

        var recordTool = new ManageRecordTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false));
        var result = await recordTool.manage_record_async(
            action: "read",
            entity_name: "account",
            record_id: Guid.NewGuid().ToString(),
            partition_id: "p-east");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Elastic");
    }

    [TestMethod]
    public async Task ElasticRecord_ReadAndDelete_TwoRecordsDifferentPartitions_TargetsExactPartition()
    {
        var elasticTable = TestMetadata.Entity("new_telemetry", "Telemetry",
            TestMetadata.String("new_name", "Name"));
        elasticTable.TableType = "Elastic";
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(elasticTable, "new_name");
        _entities.Add(elasticTable);

        var idEast = Guid.NewGuid();
        var idWest = Guid.NewGuid();
        var store = new Dictionary<(Guid id, string partition), Entity>
        {
            [(idEast, "p-east")] = new Entity("new_telemetry", idEast)
            {
                ["new_name"] = "East Row",
                ["partitionid"] = "p-east"
            },
            [(idWest, "p-west")] = new Entity("new_telemetry", idWest)
            {
                ["new_name"] = "West Row",
                ["partitionid"] = "p-west"
            }
        };

        var capturedRetrieves = new List<RetrieveRequest>();
        var capturedDeletes = new List<DeleteRequest>();

        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = _entities.ToArray() }
            },
            RetrieveEntityRequest r => HandleRetrieveEntity(r),
            RetrieveRequest rr => HandlePartitionRetrieve(rr),
            DeleteRequest dr => HandlePartitionDelete(dr),
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        OrganizationResponse HandlePartitionRetrieve(RetrieveRequest rr)
        {
            capturedRetrieves.Add(rr);
            var part = rr.Parameters.TryGetValue("partitionId", out var pVal) ? pVal?.ToString() ?? "" : "";
            Assert.AreEqual(part, rr.Target.KeyAttributes.TryGetValue("partitionid", out var kVal) ? kVal?.ToString() : part);
            if (!store.TryGetValue((rr.Target.Id, part), out var found))
                throw new InvalidOperationException("Not found");
            return new RetrieveResponse { Results = { ["Entity"] = found } };
        }

        OrganizationResponse HandlePartitionDelete(DeleteRequest dr)
        {
            _writeCount++;
            capturedDeletes.Add(dr);
            var part = dr.Parameters.TryGetValue("partitionId", out var pVal) ? pVal?.ToString() ?? "" : "";
            store.Remove((dr.Target.Id, part));
            return new DeleteResponse();
        }

        var recordTool = new ManageRecordTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true));

        var readEast = await recordTool.manage_record_async(
            action: "read",
            entity_name: "new_telemetry",
            record_id: idEast.ToString(),
            partition_id: "p-east");

        var readWest = await recordTool.manage_record_async(
            action: "read",
            entity_name: "new_telemetry",
            record_id: idWest.ToString(),
            partition_id: "p-west");

        Assert.IsFalse(readEast.IsError == true, readEast.GetText());
        Assert.IsFalse(readWest.IsError == true, readWest.GetText());
        Assert.AreEqual("East Row", Structured(readEast).GetProperty("fields").GetProperty("new_name").GetString());
        Assert.AreEqual("p-east", Structured(readEast).GetProperty("partitionId").GetString());
        Assert.AreEqual("West Row", Structured(readWest).GetProperty("fields").GetProperty("new_name").GetString());
        Assert.AreEqual("p-west", Structured(readWest).GetProperty("partitionId").GetString());
        Assert.AreEqual("p-east", capturedRetrieves[0].Target.KeyAttributes["partitionid"]);
        Assert.AreEqual("p-west", capturedRetrieves[1].Target.KeyAttributes["partitionid"]);

        var deleteEast = await recordTool.manage_record_async(
            action: "delete",
            entity_name: "new_telemetry",
            record_id: idEast.ToString(),
            partition_id: "p-east");

        Assert.IsFalse(deleteEast.IsError == true, deleteEast.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.AreEqual(1, capturedDeletes.Count);
        Assert.AreEqual("p-east", capturedDeletes[0].Parameters["partitionId"]);
        Assert.AreEqual(idEast, capturedDeletes[0].Target.Id);
        Assert.IsFalse(store.ContainsKey((idEast, "p-east")));
        Assert.IsTrue(store.ContainsKey((idWest, "p-west")));
    }

    [TestMethod]
    public async Task ElasticRecord_Update_ChangingPartitionIdInFieldsOrParam_BlockedWithZeroWrites()
    {
        var elasticTable = TestMetadata.Entity("new_telemetry", "Telemetry",
            TestMetadata.String("new_name", "Name"));
        elasticTable.TableType = "Elastic";
        _entities.Add(elasticTable);

        _fake.OnUpdate = _ => _writeCount++;

        var recordTool = new ManageRecordTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false));
        var recordId = Guid.NewGuid().ToString();

        var r1 = await recordTool.manage_record_async(
            action: "update",
            entity_name: "new_telemetry",
            record_id: recordId,
            fields_json: "{\"partitionid\":\"p-west\"}");

        var r2 = await recordTool.manage_record_async(
            action: "update",
            entity_name: "new_telemetry",
            record_id: recordId,
            fields_json: "{\"partition_id\":\"p-west\"}");

        var r3 = await recordTool.manage_record_async(
            action: "update",
            entity_name: "new_telemetry",
            record_id: recordId,
            fields_json: "{\"new_name\":\"Updated\"}",
            partition_id: "p-west");

        Assert.IsTrue(r1.IsError == true);
        Assert.IsTrue(r2.IsError == true);
        Assert.IsTrue(r3.IsError == true);
        StringAssert.Contains(r1.GetText(), "partitionid");
        StringAssert.Contains(r2.GetText(), "partition_id");
        StringAssert.Contains(r3.GetText(), "partitionid");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task ElasticRecord_Create_DryRun_WithTtlAndPartition_ZeroWrites()
    {
        var elasticTable = TestMetadata.Entity("new_telemetry", "Telemetry",
            TestMetadata.String("new_name", "Name"));
        elasticTable.TableType = "Elastic";
        _entities.Add(elasticTable);

        _fake.OnCreate = _ => { _writeCount++; return Guid.NewGuid(); };

        var recordTool = new ManageRecordTool(_fake.Client, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(true));
        var result = await recordTool.manage_record_async(
            action: "create",
            entity_name: "new_telemetry",
            fields_json: "{\"new_name\":\"Sensor\",\"ttlinseconds\":600,\"partition_id\":\"p-east\"}");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, _writeCount);
        var json = Structured(result);
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        Assert.AreEqual("p-east", json.GetProperty("partitionId").GetString());
    }
}
