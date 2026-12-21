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
using System.Linq;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageTable;

/// <summary>
/// Error and rare-branch coverage for <see cref="ManageTableTool"/>: failed
/// solution resolution, ambiguous entity resolution for logical_name, the
/// create-intent guard after an unknown logical_name, the outer exception
/// handler (default publisher prefix rejected by DataverseNamer), derived-name
/// collisions, non-underscored primary attribute names, and the
/// SyncToExternalSearchIndex change guards on update.
/// </summary>
[TestClass]
public sealed class ManageTableErrorPathCoverageTests
{
    private static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestInitialize]
    public void Setup() => MetadataOperationWaitHelper.WaitScalePercent = 0;

    [TestMethod]
    public void Create_UnknownSolution_ReportsResolutionFailure()
    {
        using var harness = new TableHarness();
        harness.SolutionRow = null; // nothing resolvable for 'MissingSolution'
        var result = harness.NewTool().manage_table(
            display_name: "Widget", display_collection_name: "Widgets", solution_name: "MissingSolution");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "inspect_metadata(resource='solution_components')");
    }

    [TestMethod]
    public void LogicalName_AmbiguousDisplayName_ReportsAmbiguity()
    {
        using var harness = new TableHarness();
        harness.Entities.Add(TestMetadata.Entity("mt_dup_a", "Dup Thing"));
        harness.Entities.Add(TestMetadata.Entity("mt_dup_b", "Dup Thing"));

        var result = harness.NewTool().manage_table(logical_name: "Dup Thing");

        Assert.IsTrue(result.IsError == true, result.GetText());
        // FormatAmbiguous wording — no "Ambiguous" tag appears in the message.
        StringAssert.Contains(result.GetText(), "Multiple candidates match 'Dup Thing' during display name search.");
        StringAssert.Contains(result.GetText(), "Use inspect_metadata(resource='tables') to list entities.");
    }

    [TestMethod]
    public void LogicalName_NotFound_WithoutCollectionName_IsRejected()
    {
        using var harness = new TableHarness();
        harness.Entities.Add(TestMetadata.Entity("mt_known", "Known"));

        var result = harness.NewTool().manage_table(logical_name: "mt_ghost", display_name: "Widget");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "No existing entity found for logical_name 'mt_ghost'");
    }

    [TestMethod]
    public void ExplicitCreate_RejectsAnExistingTable()
    {
        using var harness = new TableHarness();
        harness.Entities.Add(TestMetadata.Entity("mt_existing", "Existing"));
        var tool = harness.NewTool();
        SetRequestedAction(tool, "create");

        var result = tool.manage_table(logical_name: "mt_existing");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Table 'mt_existing' already exists.");
        StringAssert.Contains(result.GetText(), "Use action='update' or action='upsert'");
    }

    [TestMethod]
    public void ExplicitUpdate_RejectsAnUnknownTable()
    {
        using var harness = new TableHarness();
        var tool = harness.NewTool();
        SetRequestedAction(tool, "update");

        var result = tool.manage_table(logical_name: "mt_missing");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Table 'mt_missing' not found.");
        StringAssert.Contains(result.GetText(), "use action='create'/'upsert'");
    }

    [TestMethod]
    public void Create_RejectsInvalidTypeOfflineSettingsAndActivityPrimaryOverride()
    {
        using var harness = new TableHarness();
        var tool = harness.NewTool(dryRun: true);

        var invalidType = tool.manage_table(display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKit", table_type: "Custom");
        Assert.IsTrue(invalidType.IsError == true, invalidType.GetText());
        StringAssert.Contains(invalidType.GetText(), "Invalid table_type 'Custom'");

        var offline = tool.manage_table(display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKit", is_available_offline: true);
        Assert.IsTrue(offline.IsError == true, offline.GetText());
        StringAssert.Contains(offline.GetText(), "Enabling offline access requires an existing table");

        var activityPrimary = tool.manage_table(display_name: "Activity", display_collection_name: "Activities",
            solution_name: "DevKit", table_type: "Activity", primary_attribute_name: "name");
        Assert.IsTrue(activityPrimary.IsError == true, activityPrimary.GetText());
        StringAssert.Contains(activityPrimary.GetText(), "Custom activity tables require the Subject primary column");

        var activityMailMerge = tool.manage_table(display_name: "Activity", display_collection_name: "Activities",
            solution_name: "DevKit", table_type: "Activity", is_mail_merge_enabled: true);
        Assert.IsTrue(activityMailMerge.IsError == true, activityMailMerge.GetText());
        StringAssert.Contains(activityMailMerge.GetText(), "Custom activity tables cannot enable mail merge");

        var activityOffline = tool.manage_table(display_name: "Activity", display_collection_name: "Activities",
            solution_name: "DevKit", table_type: "Activity", is_available_offline: false);
        Assert.IsTrue(activityOffline.IsError == true, activityOffline.GetText());
        StringAssert.Contains(activityOffline.GetText(), "Custom activity tables require offline availability");

        var activityOwnership = tool.manage_table(display_name: "Activity", display_collection_name: "Activities",
            solution_name: "DevKit", table_type: "Activity", ownership_type: "Organization");
        Assert.IsTrue(activityOwnership.IsError == true, activityOwnership.GetText());
        StringAssert.Contains(activityOwnership.GetText(), "Custom activity tables require User ownership");

        var invalidOwnership = tool.manage_table(display_name: "Widget", display_collection_name: "Widgets",
            solution_name: "DevKit", ownership_type: "Team");
        Assert.IsTrue(invalidOwnership.IsError == true, invalidOwnership.GetText());
        StringAssert.Contains(invalidOwnership.GetText(), "Invalid ownership_type 'Team'");
    }

    [TestMethod]
    public void Create_RejectsPrimarySchemaNameWithoutPublisherPrefix()
    {
        using var harness = new TableHarness();

        var result = harness.NewTool(dryRun: true).manage_table(
            display_name: "Widget", display_collection_name: "Widgets", solution_name: "DevKit",
            primary_attribute_schema_name: "name");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "primary_attribute_schema_name 'name' must start with the publisher prefix 'dev_'");
    }

    [TestMethod]
    public void Create_DefaultPublisherPrefix_OuterCatchReportsFriendlyError()
    {
        using var harness = new TableHarness(publisherPrefix: "new");
        var result = harness.NewTool().manage_table(
            display_name: "Widget", display_collection_name: "Widgets", solution_name: "DevKit");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "default publisher prefix");
    }

    [TestMethod]
    public async Task CreateNewEntity_WithoutDisplayName_IsRejected()
    {
        var tool = new ManageTableTool(null!, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(true));

        var result = await InvokePrivate<Task<CallToolResult>>(tool, "CreateNewEntityAsync",
            "", "", "", null, null, null, null, "", "", "", "", 100, "", "", null, null, "", "", new EntityMetadata());

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "display_name is required when creating a new entity");
    }

    [TestMethod]
    public void Create_DerivedLogicalNameAlreadyExists_IsRejected()
    {
        using var harness = new TableHarness();
        harness.Entities.Add(TestMetadata.Entity("dev_collidea", "A Different Name"));

        var result = harness.NewTool().manage_table(
            display_name: "Collidea", display_collection_name: "Collideas", solution_name: "DevKit");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "because derived logical name 'dev_collidea' already exists");
    }

    [TestMethod]
    public void Create_DerivedLogicalNameMatchingOtherDisplayNames_IsAllowed()
    {
        using var harness = new TableHarness();
        harness.Entities.Add(TestMetadata.Entity("mt_amb_1", "dev_ambig"));
        harness.Entities.Add(TestMetadata.Entity("mt_amb_2", "dev_ambig"));

        var result = harness.NewTool(dryRun: true).manage_table(
            display_name: "Ambig", display_collection_name: "Ambigs", solution_name: "DevKit");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = harness.Structured(result);
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        Assert.AreEqual("dev_ambig", json.GetProperty("logicalName").GetString());
    }

    [TestMethod]
    public void Create_PrimaryAttributeNameWithoutUnderscore_UsedAsIs()
    {
        using var harness = new TableHarness();
        var result = harness.NewTool(dryRun: true).manage_table(
            display_name: "Plain", display_collection_name: "Plains", solution_name: "DevKit",
            primary_attribute_name: "name");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = harness.Structured(result);
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        Assert.AreEqual("name", json.GetProperty("primaryAttributeName").GetString());
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public void Create_SearchEnabled_RejectedAndRedirectsToSearchIndex(bool dryRun, bool searchEnabled)
    {
        using var harness = new TableHarness();

        var result = harness.NewTool(dryRun).manage_table(
            display_name: "Widget", display_collection_name: "Widgets", solution_name: "DevKit", is_search_enabled: searchEnabled);

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "manage_admin(resource='search_index', action='set_table')");
        Assert.IsNull(harness.CapturedCreate);
        Assert.AreEqual(0, harness.PublishedCount);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Update_SearchEnabled_RejectedAndRedirectsToSearchIndex(bool searchEnabled)
    {
        using var harness = new TableHarness();
        harness.Entities.Add(TestMetadata.Entity("mt_search", "Search"));

        var result = harness.NewTool().manage_table(logical_name: "mt_search", is_search_enabled: searchEnabled);

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "manage_admin(resource='search_index', action='set_table')");
        Assert.IsNull(harness.CapturedUpdate);
        Assert.AreEqual(0, harness.PublishedCount);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Update_AuditEnabled_RejectedAndRedirectsToAudit(bool auditEnabled)
    {
        using var harness = new TableHarness();
        harness.Entities.Add(TestMetadata.Entity("mt_audit", "Audit"));

        var result = harness.NewTool().manage_table(logical_name: "mt_audit", is_audit_enabled: auditEnabled);

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "manage_admin(resource='audit', action='set_table')");
        Assert.IsNull(harness.CapturedUpdate);
        Assert.AreEqual(0, harness.PublishedCount);
    }

    [TestMethod]
    public void Update_OfflineRequiresPublishedTrackingButCanBeTurnedOff()
    {
        using var harness = new TableHarness();
        var entity = TestMetadata.Entity("mt_offline", "Offline");
        entity.ChangeTrackingEnabled = true;
        entity.IsOfflineInMobileClient = new BooleanManagedProperty(true);
        entity.IsAvailableOffline = true;
        harness.Entities.Add(entity);
        harness.PublishedMetadata = new EntityMetadata { LogicalName = entity.LogicalName, MetadataId = entity.MetadataId, ChangeTrackingEnabled = false };
        var tool = harness.NewTool();

        var blocked = tool.manage_table(logical_name: "mt_offline", is_mobile_offline_enabled: true);

        Assert.IsTrue(blocked.IsError == true, blocked.GetText());
        StringAssert.Contains(blocked.GetText(), "requires Change Tracking to be already enabled in published metadata");
        Assert.IsNull(harness.CapturedUpdate);
        Assert.AreEqual(0, harness.PublishedCount);

        var disabled = tool.manage_table(logical_name: "mt_offline", is_mobile_offline_enabled: false, is_available_offline: false);

        Assert.IsFalse(disabled.IsError == true, disabled.GetText());
        Assert.IsNotNull(harness.CapturedUpdate);
        Assert.IsFalse(harness.CapturedUpdate.Entity.IsOfflineInMobileClient.Value);
        Assert.IsFalse(harness.CapturedUpdate.Entity.IsAvailableOffline);
        Assert.IsNull(harness.CapturedUpdate.Entity.ChangeTrackingEnabled);
        Assert.AreEqual(0, harness.PublishedCount, "Do not publish unapproved draft Change Tracking with an offline update.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Update_VectorIcon_SendsResolvedSolutionAndPublishes(bool failSolutionAdd)
    {
        using var harness = new TableHarness();
        harness.FailSolutionAdd = failSolutionAdd;
        var entity = TestMetadata.Entity("ab_bank", "Bank");
        entity.MetadataId = Guid.NewGuid();
        entity.IconVectorName = "ab_/images/svg/old.svg";
        TestMetadata.Set(entity, nameof(EntityMetadata.OwnershipType), (OwnershipTypes?)OwnershipTypes.OrganizationOwned);
        TestMetadata.Set(entity, nameof(EntityMetadata.TableType), "Elastic");
        TestMetadata.Set(entity, nameof(EntityMetadata.PrimaryNameAttribute), "ab_name");
        harness.Entities.Add(entity);

        var result = harness.NewTool().manage_table(logical_name: "ab_bank",
            icon_vector_name: " ab_/images/svg/ab_bank.svg ", solution_name: "DevKit Solution");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsNotNull(harness.CapturedUpdate);
        Assert.AreEqual("ab_/images/svg/ab_bank.svg", harness.CapturedUpdate.Entity.IconVectorName);
        Assert.AreEqual("DevKit", harness.CapturedUpdate.SolutionUniqueName);
        Assert.AreEqual(1, harness.PublishedCount);
        var json = harness.Structured(result);
        Assert.AreEqual("DevKit", json.GetProperty("solutionName").GetString());
        Assert.AreEqual(!failSolutionAdd, json.GetProperty("isAddToSolution").GetBoolean());
        Assert.AreEqual("AddSolutionComponentRequest", json.GetProperty("addToSolutionMethod").GetString());
        Assert.IsNotNull(harness.CapturedSolutionAdd);
        Assert.AreEqual(1, harness.CapturedSolutionAdd.ComponentType);
        Assert.AreEqual(entity.MetadataId.Value, harness.CapturedSolutionAdd.ComponentId);
        Assert.AreEqual("DevKit", harness.CapturedSolutionAdd.SolutionUniqueName);
        Assert.IsTrue(harness.CapturedSolutionAdd.DoNotIncludeSubcomponents);
        Assert.AreEqual(failSolutionAdd, json.TryGetProperty("warnings", out _), result.GetText());
        if (failSolutionAdd)
            Assert.AreEqual("Simulated solution failure.", json.GetProperty("addToSolutionWarning").GetString());
        var change = json.GetProperty("changes").GetProperty("iconVectorName");
        Assert.AreEqual("ab_/images/svg/old.svg", change.GetProperty("oldValue").GetString());
        Assert.AreEqual("ab_/images/svg/ab_bank.svg", change.GetProperty("newValue").GetString());
    }

    [TestMethod]
    public void Update_WithManagedTargetSolution_DoesNotWrite()
    {
        using var harness = new TableHarness();
        harness.Entities.Add(TestMetadata.Entity("ab_bank", "Bank"));
        harness.SolutionRow!["ismanaged"] = true;

        var result = harness.NewTool().manage_table(logical_name: "ab_bank", description: "Updated",
            solution_name: "DevKit Solution");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Pass an unmanaged solution");
        Assert.IsNull(harness.CapturedUpdate);
        Assert.IsNull(harness.CapturedSolutionAdd);
    }

    [TestMethod]
    public void Update_VectorIcon_DryRunShowsChangeWithoutWriting()
    {
        using var harness = new TableHarness();
        var entity = TestMetadata.Entity("ab_bank", "Bank");
        harness.Entities.Add(entity);

        var result = harness.NewTool(dryRun: true).manage_table(logical_name: "ab_bank",
            icon_vector_name: "ab_/images/svg/ab_bank.svg", solution_name: "DevKit Solution");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "[DryRun]");
        var json = harness.Structured(result);
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        var change = json.GetProperty("changes").GetProperty("iconVectorName");
        Assert.AreEqual("", change.GetProperty("oldValue").GetString());
        Assert.AreEqual("ab_/images/svg/ab_bank.svg", change.GetProperty("newValue").GetString());
        Assert.IsNull(entity.IconVectorName);
        Assert.IsNull(harness.CapturedUpdate);
        Assert.IsNull(harness.CapturedSolutionAdd);
        Assert.AreEqual(0, harness.PublishedCount);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("ab_/images/svg/ab_bank.svg")]
    public void Update_VectorIcon_EmptyOrCurrentValueDoesNotWrite(string iconVectorName)
    {
        using var harness = new TableHarness();
        var entity = TestMetadata.Entity("ab_bank", "Bank");
        entity.IconVectorName = "ab_/images/svg/ab_bank.svg";
        harness.Entities.Add(entity);

        var result = harness.NewTool().manage_table(logical_name: "ab_bank", icon_vector_name: iconVectorName);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual("not_executed", harness.Structured(result).GetProperty("status").GetString());
        Assert.IsNull(harness.CapturedUpdate);
        Assert.AreEqual(0, harness.PublishedCount);
    }

    [TestMethod]
    public void Create_VectorIcon_RequiresAnExistingTable()
    {
        using var harness = new TableHarness();

        var result = harness.NewTool().manage_table(logical_name: "dev_bank", display_name: "Bank",
            display_collection_name: "Banks", solution_name: "DevKit", icon_vector_name: "dev_/images/svg/dev_bank.svg");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "icon_vector_name can only be set on an existing table");
        Assert.IsNull(harness.CapturedCreate);
    }

    // â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
    // harness
    // â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    private static T InvokePrivate<T>(object target, string methodName, params object?[] args)
    {
        var method = target.GetType().GetMethod(methodName, PrivateInstance)!;
        try
        {
            return (T)method.Invoke(target, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw ex.InnerException;
        }
    }

    private static void SetRequestedAction(ManageTableTool tool, string action) =>
        typeof(ManageTableTool).GetProperty("RequestedAction", PrivateInstance)!.SetValue(tool, action);

    /// <summary>
    /// FakeSdkClient wired for manage_table flows: entity metadata reads,
    /// CreateEntity/UpdateEntity, publish, solution/publisher resolution and
    /// the organization language row.
    /// </summary>
    private sealed class TableHarness : IDisposable
    {
        public FakeSdkClient Fake { get; } = new();
        public List<EntityMetadata> Entities { get; } = new();
        public Entity? SolutionRow { get; set; }
        public EntityMetadata? PublishedMetadata { get; set; }
        public int PublishedCount { get; private set; }
        public CreateEntityRequest? CapturedCreate { get; private set; }
        public UpdateEntityRequest? CapturedUpdate { get; private set; }
        public AddSolutionComponentRequest? CapturedSolutionAdd { get; private set; }
        public bool FailSolutionAdd { get; set; }

        public TableHarness(string publisherPrefix = "dev")
        {
            var publisherId = Guid.NewGuid();
            SolutionRow = new Entity("solution", Guid.NewGuid())
            {
                ["friendlyname"] = "DevKit Solution",
                ["uniquename"] = "DevKit",
                ["publisherid"] = new EntityReference("publisher", publisherId)
            };

            Fake.OnExecute = request => request switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
                {
                    Results = { ["EntityMetadata"] = Entities.ToArray() }
                },
                RetrieveEntityRequest r when PublishedMetadata != null && !r.RetrieveAsIfPublished => new RetrieveEntityResponse
                {
                    Results = { ["EntityMetadata"] = PublishedMetadata }
                },
                RetrieveEntityRequest r => new RetrieveEntityResponse
                {
                    Results = { ["EntityMetadata"] = Entities.FirstOrDefault(e =>
                            string.Equals(e.LogicalName, r.LogicalName, StringComparison.OrdinalIgnoreCase))
                        ?? new EntityMetadata { LogicalName = r.LogicalName } }
                },
                CreateEntityRequest c => Create(c),
                UpdateEntityRequest u => Update(u),
                AddSolutionComponentRequest a => AddToSolution(a),
                PublishXmlRequest => Publish(),
                _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
            };
            Fake.OnRetrieveMultiple = query => query switch
            {
                QueryExpression qe when qe.EntityName == "solution" => SolutionRow != null
                    ? new EntityCollection(new[] { SolutionRow })
                    : new EntityCollection(),
                FetchExpression => new EntityCollection(new[] { new Entity("organization") { ["languagecode"] = 1033 } }),
                _ => new EntityCollection()
            };
            Fake.OnRetrieve = (entityName, id, _) => entityName == "publisher"
                ? new Entity("publisher", id)
                {
                    ["customizationprefix"] = publisherPrefix,
                    ["customizationoptionvalueprefix"] = 10000
                }
                : throw new InvalidOperationException($"Unexpected retrieve of '{entityName}'");
        }

        public ManageTableTool NewTool(bool dryRun = false) =>
            new(Fake.Client, new McpDryRunOptions { DryRun = dryRun }, DryRunTestHelpers.NormalContext());

        public JsonElement Structured(CallToolResult result) =>
            JsonSerializer.Deserialize<JsonElement>(result.StructuredContent!.Value.GetRawText());

        private OrganizationResponse Create(CreateEntityRequest request)
        {
            CapturedCreate = request;
            var response = new CreateEntityResponse();
            response.Results["EntityId"] = Guid.NewGuid();
            return response;
        }

        private OrganizationResponse Update(UpdateEntityRequest request)
        {
            CapturedUpdate = request;
            return new UpdateEntityResponse();
        }

        private OrganizationResponse AddToSolution(AddSolutionComponentRequest request)
        {
            CapturedSolutionAdd = request;
            if (FailSolutionAdd)
                throw new InvalidOperationException("Simulated solution failure.");
            return new AddSolutionComponentResponse();
        }

        private OrganizationResponse Publish()
        {
            PublishedCount++;
            return new PublishXmlResponse();
        }

        public void Dispose() => Fake.Dispose();
    }
}
