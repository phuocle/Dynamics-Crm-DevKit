using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using FakeItEasy;
using CliManageTableTool = DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageTableTool;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Messages;
using ModelContextProtocol.Protocol;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageTable;

/// <summary>
/// manage_table create/update flows on a FakeSdkClient: solution + publisher
/// resolution, collision detection, CreateEntityRequest/UpdateEntityRequest,
/// publish and the structured result fields.
/// </summary>
[TestClass]
public sealed class ManageTableFakeSdkCoverageTests
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _entities = null!;
    private Entity? _solutionRow;
    private CreateEntityRequest? _capturedCreate;
    private UpdateEntityRequest? _capturedUpdate;
    private UpdateAttributeRequest? _capturedPrimaryUpdate;
    private PublishXmlRequest? _capturedPublish;
    private bool _returnDifferentPrimaryLength;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _entities = new List<EntityMetadata>();
        _solutionRow = new Entity("solution", Guid.NewGuid())
        {
            ["friendlyname"] = "DevKit Solution",
            ["uniquename"] = "DevKitSolution",
            ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
        };
        _fake.OnExecute = ExecuteHandler;
        _fake.OnRetrieveMultiple = RetrieveMultipleHandler;
        _fake.OnRetrieve = (entityName, id, _) =>
            entityName == "publisher"
                ? new Entity("publisher", id)
                {
                    ["customizationprefix"] = "all",
                    ["customizationoptionvalueprefix"] = 10000
                }
                : throw new InvalidOperationException($"Unexpected retrieve of '{entityName}'");
    }

    [TestCleanup]
    public void Dispose() => _fake.Dispose();

    private OrganizationResponse ExecuteHandler(OrganizationRequest request) => request switch
    {
        RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
        {
            Results = { ["EntityMetadata"] = _entities.ToArray() }
        },
        RetrieveEntityRequest r => new RetrieveEntityResponse
        {
            Results = { ["EntityMetadata"] = _entities.FirstOrDefault(e => e.LogicalName == r.LogicalName)
                ?? (object)new EntityMetadata { LogicalName = r.LogicalName } }
        },
        CreateEntityRequest c => BuildResponse(c, () =>
        {
            _capturedCreate = c;
            var resp = new CreateEntityResponse();
            var id = Guid.NewGuid();
            resp.Results["EntityId"] = id;
            _entities.Add(new EntityMetadata
            {
                LogicalName = c.Entity.LogicalName, MetadataId = id, IsActivity = c.Entity.IsActivity,
                HasNotes = c.HasNotes, HasFeedback = c.Entity.IsActivity,
                IsConnectionsEnabled = new BooleanManagedProperty(c.Entity.IsActivity == true),
                IsValidForQueue = new BooleanManagedProperty(c.Entity.IsActivity == true)
            });
            return resp;
        }),
        RetrieveAttributeRequest r when _capturedCreate != null &&
            r.EntityLogicalName == _capturedCreate.Entity.LogicalName &&
            r.LogicalName == _capturedCreate.PrimaryAttribute.LogicalName => new RetrieveAttributeResponse
        {
            Results = { ["AttributeMetadata"] = _returnDifferentPrimaryLength
                ? new StringAttributeMetadata
                {
                    MetadataId = Guid.NewGuid(),
                    LogicalName = _capturedCreate.PrimaryAttribute.LogicalName,
                    SchemaName = _capturedCreate.PrimaryAttribute.SchemaName,
                    MaxLength = 50
                }
                : _capturedCreate.PrimaryAttribute }
        },
        UpdateAttributeRequest u => BuildResponse(u, () =>
        {
            _capturedPrimaryUpdate = u;
            return new UpdateAttributeResponse();
        }),
        UpdateEntityRequest u => BuildResponse(u, () =>
        {
            _capturedUpdate = u;
            return new UpdateEntityResponse();
        }),
        PublishXmlRequest p => BuildResponse(p, () =>
        {
            _capturedPublish = p;
            return new PublishXmlResponse();
        }),
        _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
    };

    private static OrganizationResponse BuildResponse(OrganizationRequest request, Func<OrganizationResponse> factory)
    {
        Assert.IsInstanceOfType<OrganizationRequest>(request);
        return factory();
    }

    private EntityCollection RetrieveMultipleHandler(QueryBase query)
    {
        var entityName = query switch
        {
            FetchExpression fetch => FetchEntityName(fetch.Query),
            QueryExpression qe => qe.EntityName,
            _ => null
        };
        if (entityName == "solution" && _solutionRow != null)
            return new EntityCollection(new[] { _solutionRow });
        if (entityName == "organization")
            return new EntityCollection(new[] { new Entity("organization") { ["languagecode"] = 1033 } });
        return new EntityCollection();
    }

    private static string? FetchEntityName(string fetchXml)
    {
        if (string.IsNullOrEmpty(fetchXml)) return null;
        var marker = "entity name='";
        var idx = fetchXml.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return null;
        var start = idx + marker.Length;
        var end = fetchXml.IndexOf('\'', start);
        return end < 0 ? null : fetchXml[start..end];
    }

    private CliManageTableTool NewTool(bool dryRun = false) =>
        new(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, DryRunTestHelpers.NormalContext());

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    // ──────────────────────────────────────────────

    [TestMethod]
    public void Create_FullFlow_PublishesAndReturnsMetadata()
    {
        var result = NewTool().manage_table(
            display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKitSolution", description: "Widget table",
            is_audit_enabled: true);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.AreEqual("created", json.GetProperty("status").GetString());
        Assert.AreEqual("all_Widget", json.GetProperty("schemaName").GetString());
        Assert.AreEqual("all_widget", json.GetProperty("logicalName").GetString());
        Assert.AreEqual("all_name", json.GetProperty("primaryAttributeName").GetString());
        Assert.AreEqual("Name", json.GetProperty("primaryAttributeDisplayName").GetString());
        Assert.AreEqual("UserOwned", json.GetProperty("ownershipType").GetString());
        Assert.IsTrue(json.GetProperty("published").GetBoolean());
        Assert.AreEqual("DevKitSolution", json.GetProperty("solutionName").GetString());
        Assert.AreEqual("all_Widget", (string)_capturedCreate!.Entity.SchemaName);
        Assert.IsTrue(_capturedCreate.PrimaryAttribute.SchemaName!.StartsWith("all_"));
        Assert.IsFalse(_capturedCreate.Entity.IsActivity);
        Assert.IsFalse(_capturedCreate.Entity.ChangeTrackingEnabled);
        Assert.IsFalse(_capturedCreate.Entity.SyncToExternalSearchIndex);
        Assert.IsFalse(_capturedCreate.Entity.IsDuplicateDetectionEnabled.Value);
        Assert.IsFalse(_capturedCreate.HasActivities);
        Assert.IsFalse(_capturedCreate.HasNotes);
    }

    [TestMethod]
    public void Create_DuplicateDetectionEnabled_SendsManagedProperty()
    {
        var result = NewTool().manage_table(
            display_name: "Widget", display_collection_name: "Widgets", solution_name: "DevKitSolution",
            is_duplicate_detection_enabled: true);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsNotNull(_capturedCreate);
        Assert.IsTrue(_capturedCreate.Entity.IsDuplicateDetectionEnabled.Value);
    }

    [TestMethod]
    public void Create_DryRun_ReportsNotExecuted()
    {
        var result = NewTool(dryRun: true).manage_table(
            display_name: "Widget", display_collection_name: "Widgets", solution_name: "DevKitSolution");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "type 'Standard'");
        Assert.AreEqual("not_executed", Structured(result).GetProperty("status").GetString());
        Assert.IsNull(_capturedCreate, "Dry run must not create metadata.");
    }

    [TestMethod]
    public async Task Create_CustomActivity_UsesDataverseRequiredSettings()
    {
        var info = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => info.ConnectedOrgUri).Returns(new Uri("https://dev.example.invalid"));
        var connection = new ConnectionBundle("dev", _fake.Client, false, null, _fake.Client, _fake.Client,
            info, null, null, bypassElicitation: false, bypassUnsupportedElicitation: true);
        var prompts = new List<ElicitRequestParams>();
        var tool = new CliManageTableTool(_fake.Client, connection.Options, connection.Context)
        {
            Connection = connection,
            AskUser = (form, _) =>
            {
                prompts.Add(form);
                Assert.IsNull(_capturedCreate);
                return Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement> { ["confirmCreateActivityTable"] = JsonSerializer.SerializeToElement(true) }
                });
            }
        };
        var result = await tool.ManageTableAsync(
            display_name: "Site Visit", display_collection_name: "Site Visits",
            solution_name: "DevKitSolution", table_type: "Activity");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var prompt = prompts.Single();
        StringAssert.Contains(prompt.Message, "Notes");
        StringAssert.Contains(prompt.Message, "dev.example.invalid");
        StringAssert.Contains(prompt.Message, "DevKitSolution");
        Assert.IsNotNull(_capturedCreate);
        Assert.IsTrue(_capturedCreate.Entity.IsActivity);
        Assert.AreEqual(OwnershipTypes.UserOwned, _capturedCreate.Entity.OwnershipType);
        Assert.AreEqual("Subject", _capturedCreate.PrimaryAttribute.SchemaName);
        Assert.AreEqual("subject", _capturedCreate.PrimaryAttribute.LogicalName);
        Assert.IsTrue(_capturedCreate.Entity.IsAvailableOffline);
        Assert.IsTrue(_capturedCreate.HasNotes);
        Assert.IsFalse(_capturedCreate.HasActivities);
        Assert.IsFalse(_capturedCreate.Entity.IsMailMergeEnabled.Value);
        Assert.IsFalse(_capturedCreate.Entity.ChangeTrackingEnabled);
        Assert.IsNotNull(_capturedPublish);
        var json = Structured(result);
        Assert.AreEqual("Activity", json.GetProperty("tableType").GetString());
        Assert.AreEqual("subject", json.GetProperty("primaryAttributeName").GetString());
    }

    [TestMethod]
    public void Create_ActivityWithoutForm_BlocksBeforeCreationAndPreviewsFixedSettings()
    {
        CallToolResult Create(bool dryRun) => NewTool(dryRun).manage_table(
            display_name: "Visit", display_collection_name: "Visits", solution_name: "DevKitSolution", table_type: "Activity");

        var preview = Create(true);
        Assert.AreEqual("not_executed", Structured(preview).GetProperty("status").GetString());
        StringAssert.Contains(preview.GetText(), "Feedback, Connections and Queues");
        var blocked = Create(false);
        Assert.AreEqual("confirmation_unavailable", Structured(blocked).GetProperty("status").GetString());
        Assert.IsFalse(Structured(blocked).GetProperty("executed").GetBoolean());
        Assert.IsNull(_capturedCreate);
        Assert.IsNull(_capturedPublish);
    }

    [TestMethod]
    public void Update_ActivityType_DoesNotConvertExistingTable()
    {
        _entities.Add(TestMetadata.Entity("all_widget", "Widget"));

        var result = NewTool().manage_table(logical_name: "all_widget", table_type: "Activity");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(Structured(result).GetProperty("warnings")[0].GetString(), "table_type is immutable");
        Assert.IsNull(_capturedCreate);
        Assert.IsNull(_capturedUpdate);
        Assert.IsNull(_capturedPublish);
    }

    [TestMethod]
    public void Create_RejectsEnablingRetentionUntilAfterCreation()
    {
        var result = NewTool().manage_table(display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKitSolution", is_retention_enabled: true);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "is_retention_enabled");
        Assert.IsNull(_capturedCreate);
    }

    [TestMethod]
    public void Create_OptionalTableFlags_AreSentAsMetadata()
    {
        var result = NewTool().manage_table(display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKitSolution", is_access_teams_enabled: true, is_document_management_enabled: true,
            is_onenote_integration_enabled: true, is_mail_merge_enabled: true, is_custom_help_enabled: true,
            custom_help_url: "https://example.com/help", is_mobile_offline_enabled: false, is_available_offline: false,
            is_visible_in_mobile: true, is_visible_in_mobile_client: false, is_read_only_in_mobile_client: true);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsNotNull(_capturedCreate);
        var metadata = _capturedCreate.Entity;
        Assert.IsTrue(metadata.AutoCreateAccessTeams);
        Assert.IsTrue(metadata.IsDocumentManagementEnabled);
        Assert.IsTrue(metadata.IsOneNoteIntegrationEnabled);
        Assert.IsTrue(metadata.IsMailMergeEnabled.Value);
        Assert.IsTrue(metadata.EntityHelpUrlEnabled);
        Assert.AreEqual("https://example.com/help", metadata.EntityHelpUrl);
        Assert.IsFalse(metadata.IsOfflineInMobileClient.Value);
        Assert.IsFalse(metadata.IsAvailableOffline);
        Assert.IsTrue(metadata.IsVisibleInMobile.Value);
        Assert.IsFalse(metadata.IsVisibleInMobileClient.Value);
        Assert.IsTrue(metadata.IsReadOnlyInMobileClient.Value);
        Assert.IsNull(metadata.IsRetentionEnabled);
        Assert.IsFalse(_capturedCreate.HasNotes);
        Assert.IsFalse(_capturedCreate.HasActivities);
        Assert.IsFalse(metadata.ChangeTrackingEnabled);
    }

    [TestMethod]
    public void Update_OptionalTableFlags_OnlyWritesChangedSettings()
    {
        var metadata = TestMetadata.Entity("all_widget", "Widget");
        metadata.AutoCreateAccessTeams = true;
        metadata.IsDocumentManagementEnabled = true;
        metadata.IsOneNoteIntegrationEnabled = true;
        metadata.IsMailMergeEnabled = new BooleanManagedProperty(true);
        metadata.IsVisibleInMobileClient = new BooleanManagedProperty(true);
        metadata.IsRetentionEnabled = true;
        _entities.Add(metadata);

        var result = NewTool().manage_table(logical_name: "all_widget", is_access_teams_enabled: true,
            is_document_management_enabled: false, is_onenote_integration_enabled: false,
            is_mail_merge_enabled: false, is_visible_in_mobile_client: false, is_retention_enabled: false);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsNotNull(_capturedUpdate);
        Assert.IsNotNull(_capturedPublish);
        var written = _capturedUpdate.Entity;
        Assert.IsNull(written.AutoCreateAccessTeams);
        Assert.IsFalse(written.IsDocumentManagementEnabled);
        Assert.IsFalse(written.IsOneNoteIntegrationEnabled);
        Assert.IsFalse(written.IsMailMergeEnabled.Value);
        Assert.IsFalse(written.IsVisibleInMobileClient.Value);
        Assert.IsFalse(written.IsRetentionEnabled);
        Assert.IsNull(written.ChangeTrackingEnabled);
        Assert.IsNull(written.IsActivity);
        Assert.IsFalse(_capturedUpdate.Parameters.Contains("HasNotes"));
        Assert.IsFalse(_capturedUpdate.Parameters.Contains("HasActivities"));
        var changes = Structured(result).GetProperty("changes");
        Assert.IsFalse(changes.TryGetProperty("isAccessTeamsEnabled", out _));
        Assert.AreEqual("false", changes.GetProperty("isRetentionEnabled").GetProperty("newValue").GetString());
    }

    [TestMethod]
    public void Create_OneNoteWithoutDocumentManagement_IsRejected()
    {
        var result = NewTool().manage_table(display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKitSolution", is_onenote_integration_enabled: true);

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "requires SharePoint document management");
        Assert.IsNull(_capturedCreate);
        Assert.IsNull(_capturedPublish);
    }

    [TestMethod]
    public void Create_ElasticTable_SetsTableType()
    {
        var result = NewTool().manage_table(
            display_name: "Elastic", display_collection_name: "Elastics",
            solution_name: "DevKitSolution", table_type: "Elastic");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual("Elastic", Structured(result).GetProperty("tableType").GetString());
    }

    [TestMethod]
    public void Create_AdjustsPrimaryColumnLengthWhenDataverseReturnsDifferentLength()
    {
        _returnDifferentPrimaryLength = true;

        var result = NewTool().manage_table(
            display_name: "Length Fix", display_collection_name: "Length Fixes",
            solution_name: "DevKitSolution", primary_attribute_max_length: 200);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsNotNull(_capturedPrimaryUpdate);
        Assert.AreEqual("all_lengthfix", _capturedPrimaryUpdate.EntityName);
        Assert.AreEqual(200, ((StringAttributeMetadata)_capturedPrimaryUpdate.Attribute).MaxLength);
        Assert.IsTrue(_capturedPrimaryUpdate.MergeLabels);
    }

    [TestMethod]
    public void Create_ValidationErrors()
    {
        var tool = NewTool();

        var missingCollection = tool.manage_table(display_name: "Widget", solution_name: "DevKitSolution");
        Assert.IsTrue(missingCollection.IsError == true);
        StringAssert.Contains(missingCollection.GetText(), "display_collection_name is required");

        var missingSolution = tool.manage_table(display_name: "Widget", display_collection_name: "Widgets");
        Assert.IsTrue(missingSolution.IsError == true);
        StringAssert.Contains(missingSolution.GetText(), "solution_name is required");

        var badOwnership = tool.manage_table(
            display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKitSolution", ownership_type: "Team");
        Assert.IsTrue(badOwnership.IsError == true);
        StringAssert.Contains(badOwnership.GetText(), "Invalid ownership_type");

        var badSchema = tool.manage_table(
            display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKitSolution", schema_name: "wrong_Widget");
        Assert.IsTrue(badSchema.IsError == true);
        StringAssert.Contains(badSchema.GetText(), "must start with the publisher prefix");

        var badLogical = tool.manage_table(
            display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKitSolution", logical_name: "wrong_widget");
        Assert.IsTrue(badLogical.IsError == true);
        StringAssert.Contains(badLogical.GetText(), "must start with the publisher prefix");

        var noInput = tool.manage_table();
        Assert.IsTrue(noInput.IsError == true);
        StringAssert.Contains(noInput.GetText(), "logical_name is required");
    }

    [TestMethod]
    public void Create_SchemaPrefixMismatch_ReportsSolutionName()
    {
        var result = NewTool().manage_table(
            display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKitSolution", schema_name: "other_Widget");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "DevKitSolution");
    }

    [TestMethod]
    public void Update_ExistingEntity_AppliesChangesAndWarnsOnImmutable()
    {
        var existing = TestMetadata.Entity("all_widget", "Widget", TestMetadata.String("name", "Name"));
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.OwnershipType))!.SetValue(existing, OwnershipTypes.UserOwned);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.TableType))!.SetValue(existing, "Standard");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(existing, "all_name");
        existing.IsDuplicateDetectionEnabled = new BooleanManagedProperty(true);
        existing.ChangeTrackingEnabled = true;
        existing.IsActivity = true;
        existing.IsActivityParty = true;
        existing.IsBusinessProcessEnabled = true;
        existing.IsConnectionsEnabled = new BooleanManagedProperty(true);
        existing.IsValidForQueue = new BooleanManagedProperty(true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.HasFeedback))!.SetValue(existing, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.HasNotes))!.SetValue(existing, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.HasActivities))!.SetValue(existing, true);
        _entities.Add(existing);

        var result = NewTool().manage_table(
            logical_name: "all_widget", display_name: "Gadget",
            display_collection_name: "Gadgets", description: "Updated description",
            is_quick_create_enabled: true,
            ownership_type: "Organization", table_type: "Elastic",
            primary_attribute_name: "all_other", primary_attribute_display_name: "Other Name");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.AreEqual("updated", json.GetProperty("status").GetString());
        Assert.AreEqual("Gadget", json.GetProperty("displayName").GetString());
        var warnings = json.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToList();
        foreach (var parameterName in new[] { "ownership_type", "table_type", "primary_attribute_name", "primary_attribute_display_name" })
            Assert.IsTrue(warnings.Any(warning => warning.StartsWith(parameterName + " is immutable", StringComparison.Ordinal)),
                $"Expected an immutable warning for '{parameterName}'. Got: {string.Join(" | ", warnings)}");
        Assert.IsNotNull(_capturedUpdate);
        var written = _capturedUpdate.Entity;
        Assert.AreEqual("Gadget", written.DisplayName.LocalizedLabels[0].Label);
        Assert.IsNull(written.IsDuplicateDetectionEnabled);
        Assert.IsNull(written.ChangeTrackingEnabled);
        Assert.IsNull(written.IsActivity);
        Assert.IsNull(written.IsActivityParty);
        Assert.IsNull(written.IsBusinessProcessEnabled);
        Assert.IsNull(written.IsConnectionsEnabled);
        Assert.IsNull(written.IsValidForQueue);
        Assert.IsNull(written.HasFeedback);
        Assert.IsNull(written.HasNotes);
        Assert.IsNull(written.HasActivities);
        Assert.IsFalse(_capturedUpdate.Parameters.Contains("HasNotes"));
        Assert.IsFalse(_capturedUpdate.Parameters.Contains("HasActivities"));
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public void Update_DuplicateDetectionChanged_UpdatesMetadataAndPublishes(bool current, bool requested)
    {
        var existing = TestMetadata.Entity("all_widget", "Widget");
        existing.IsDuplicateDetectionEnabled = new BooleanManagedProperty(current);
        _entities.Add(existing);

        var result = NewTool().manage_table(logical_name: "all_widget", is_duplicate_detection_enabled: requested);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsNotNull(_capturedUpdate);
        Assert.AreEqual(requested, _capturedUpdate.Entity.IsDuplicateDetectionEnabled.Value);
        Assert.IsNotNull(_capturedPublish);
        StringAssert.Contains(_capturedPublish.ParameterXml, "<entity>all_widget</entity>");
        var json = Structured(result);
        Assert.IsTrue(json.GetProperty("published").GetBoolean());
        var change = json.GetProperty("changes").GetProperty("isDuplicateDetectionEnabled");
        Assert.AreEqual(current.ToString().ToLowerInvariant(), change.GetProperty("oldValue").GetString());
        Assert.AreEqual(requested.ToString().ToLowerInvariant(), change.GetProperty("newValue").GetString());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(null)]
    public void Update_DuplicateDetectionUnchanged_DoesNotWriteOrPublish(bool? requested)
    {
        var existing = TestMetadata.Entity("all_widget", "Widget");
        existing.IsDuplicateDetectionEnabled = new BooleanManagedProperty(true);
        _entities.Add(existing);

        var result = NewTool().manage_table(logical_name: "all_widget", is_duplicate_detection_enabled: requested);

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "No changes for table");
        Assert.IsNull(_capturedUpdate);
        Assert.IsNull(_capturedPublish);
    }

    [TestMethod]
    public void Update_DuplicateDetectionDryRun_PreviewsWithoutWritingOrPublishing()
    {
        var existing = TestMetadata.Entity("all_widget", "Widget");
        existing.IsDuplicateDetectionEnabled = new BooleanManagedProperty(true);
        _entities.Add(existing);

        var result = NewTool(dryRun: true).manage_table(logical_name: "all_widget", is_duplicate_detection_enabled: false);

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "IsDuplicateDetectionEnabled: true -> false");
        Assert.AreEqual("not_executed", Structured(result).GetProperty("status").GetString());
        Assert.IsNull(_capturedUpdate);
        Assert.IsNull(_capturedPublish);
    }

    [TestMethod]
    public void Update_NoChanges_ReportsNoChanges()
    {
        var existing = TestMetadata.Entity("all_widget", "Widget");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.OwnershipType))!.SetValue(existing, OwnershipTypes.UserOwned);
        _entities.Add(existing);

        var result = NewTool().manage_table(logical_name: "all_widget");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "No changes for table");
    }

    [TestMethod]
    public void Update_LogicalNameNotFound_CreatesInstead()
    {
        var result = NewTool().manage_table(
            logical_name: "all_missing", display_name: "Widget",
            display_collection_name: "Widgets", solution_name: "DevKitSolution");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsNotNull(_capturedCreate, "Unknown logical name + display names → create path.");
    }

    [TestMethod]
    [DataRow("logical", 1)]
    [DataRow("logical", 2)]
    [DataRow("schema", 2)]
    [DataRow("display", 2)]
    public void Create_LogicalNameIsPrefixOfExistingTables_CreatesNewTable(string nameSource, int existingCount)
    {
        _entities.Add(TestMetadata.Entity("all_notification_provider", "Notification Provider"));
        if (existingCount == 2)
            _entities.Add(TestMetadata.Entity("all_notification_template", "Notification Template"));

        var result = NewTool().manage_table(
            display_name: "Notification", display_collection_name: "Notifications", solution_name: "DevKitSolution",
            logical_name: nameSource == "logical" ? "all_notification" : "",
            schema_name: nameSource == "schema" ? "all_Notification" : "");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual("created", Structured(result).GetProperty("status").GetString());
        Assert.AreEqual("all_notification", _capturedCreate?.Entity.LogicalName);
        Assert.IsNull(_capturedUpdate);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Update_ExactLogicalNameTakesPrecedenceOverOtherNameMatches(bool hasCreateParameters)
    {
        var other = TestMetadata.Entity("all_notification_provider", "Notification Provider");
        other.SchemaName = "all_Notification";
        _entities.Add(other);
        _entities.Add(TestMetadata.Entity("all_notification_template", "Notification Template"));
        _entities.Add(TestMetadata.Entity("all_notification", "Notification"));

        var result = NewTool().manage_table(logical_name: " ALL_NOTIFICATION ", description: "New description",
            display_name: hasCreateParameters ? "Notification" : "",
            display_collection_name: hasCreateParameters ? "Notifications" : "",
            solution_name: hasCreateParameters ? "DevKitSolution" : "");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual("all_notification", _capturedUpdate?.Entity.LogicalName);
        Assert.IsNull(_capturedCreate);
    }

    [TestMethod]
    public void Update_WithoutSolution_CanStillResolveOnePartialLogicalName()
    {
        _entities.Add(TestMetadata.Entity("all_notification_provider", "Provider"));

        var result = NewTool().manage_table(logical_name: "all_notification", display_name: "Updated Provider",
            display_collection_name: "Updated Providers");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual("all_notification_provider", _capturedUpdate?.Entity.LogicalName);
        Assert.IsNull(_capturedCreate);
    }

    [TestMethod]
    public void Update_WithoutCreateParameters_RejectsMultiplePartialLogicalNames()
    {
        _entities.Add(TestMetadata.Entity("all_notification_provider", "Provider"));
        _entities.Add(TestMetadata.Entity("all_notification_template", "Template"));

        var result = NewTool().manage_table(logical_name: "all_notification", description: "New description");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Multiple candidates match 'all_notification' during logical name search.");
        Assert.IsNull(_capturedCreate);
        Assert.IsNull(_capturedUpdate);
    }
}
