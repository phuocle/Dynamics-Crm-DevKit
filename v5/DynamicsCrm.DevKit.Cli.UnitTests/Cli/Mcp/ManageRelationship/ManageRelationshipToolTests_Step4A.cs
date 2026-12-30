#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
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
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRelationship;

/// <summary>
/// Step 4A (DEVKIT-RELATIONS-001) unit tests covering L239.1, L240.1, L240.2, L240.3, and L240.4.
/// </summary>
[TestClass]
public sealed class ManageRelationshipToolTests_Step4A
{
    private string _tempWorkspace = null!;
    private FakeRelationshipOrgService _service = null!;

    [TestInitialize]
    public void Setup()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _tempWorkspace = Path.Combine(Path.GetTempPath(), "devkit-rel-step4a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempWorkspace);
        _service = new FakeRelationshipOrgService();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_tempWorkspace))
                Directory.Delete(_tempWorkspace, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }

    private ManageRelationshipTool NewTool(
        bool dryRun = false,
        bool bypassElicitation = true,
        string environmentHost = "org-unit.crm.dynamics.com",
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null) =>
        new(_service, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(false, bypassElicitation: bypassElicitation))
        {
            WorkspaceFolder = _tempWorkspace,
            EnvironmentLabel = "unit",
            EnvironmentHost = environmentHost,
            AskUser = askUser
        };

    private static string Text(CallToolResult result) =>
        result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    // ─────────────────────────────────────────────────────────────────────
    // L239.1: CascadeConfiguration.Archive (blocked) & RollupView (allowlist)
    // ─────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void L239_1_Create1N_CascadeArchive_BlockedWithZeroWrites()
    {
        var result = NewTool().manage_relationship(
            action: "create_1n",
            referenced_entity: "account",
            referencing_entity: "contact",
            solution_name: "TestSolution",
            cascade_archive: "Cascade");

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "cascade_archive");
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public void L239_1_Update_CascadeArchive_BlockedWithZeroWrites()
    {
        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_contact",
            cascade_archive: "NoCascade");

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "cascade_archive");
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public void L239_1_Update_PreservesExistingArchiveValueOnRoundTrip()
    {
        _service.OneToMany["devkit_account_contact"].CascadeConfiguration.Archive = CascadeType.NoCascade;

        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_contact",
            cascade_assign: "Cascade");

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsNotNull(_service.LastUpdateRequest);
        var updated = (OneToManyRelationshipMetadata)_service.LastUpdateRequest.Relationship;
        Assert.AreEqual(CascadeType.NoCascade, updated.CascadeConfiguration.Archive);
        Assert.AreEqual(CascadeType.Cascade, updated.CascadeConfiguration.Assign);
    }

    [TestMethod]
    public void L239_1_Create1N_CascadeRollupView_ValidValuesAccepted()
    {
        var r1 = NewTool().manage_relationship(
            action: "create_1n",
            referenced_entity: "account",
            referencing_entity: "contact",
            solution_name: "TestSolution",
            cascade_rollup_view: "Cascade");
        Assert.IsFalse(r1.IsError == true, Text(r1));
        Assert.AreEqual(CascadeType.Cascade, _service.LastCreateOneToManyRequest!.OneToManyRelationship.CascadeConfiguration.RollupView);

        var r2 = NewTool().manage_relationship(
            action: "create_1n",
            referenced_entity: "account",
            referencing_entity: "contact",
            solution_name: "TestSolution",
            cascade_rollup_view: "NoCascade");
        Assert.IsFalse(r2.IsError == true, Text(r2));
        Assert.AreEqual(CascadeType.NoCascade, _service.LastCreateOneToManyRequest!.OneToManyRelationship.CascadeConfiguration.RollupView);
    }

    [TestMethod]
    public void L239_1_Create1N_And_Update_CascadeRollupView_InvalidValues_BlockedWithZeroWrites()
    {
        foreach (var invalid in new[] { "Active", "UserOwned", "RemoveLink", "Restrict", "Bogus" })
        {
            var createResult = NewTool().manage_relationship(
                action: "create_1n",
                referenced_entity: "account",
                referencing_entity: "contact",
                solution_name: "TestSolution",
                cascade_rollup_view: invalid);
            Assert.IsTrue(createResult.IsError == true, $"Expected create_1n error for RollupView='{invalid}'");
            StringAssert.Contains(Text(createResult), "cascade_rollup_view");

            var updateResult = NewTool().manage_relationship(
                action: "update",
                relationship_name: "devkit_account_contact",
                cascade_rollup_view: invalid);
            Assert.IsTrue(updateResult.IsError == true, $"Expected update error for RollupView='{invalid}'");
            StringAssert.Contains(Text(updateResult), "cascade_rollup_view");
        }

        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public void L239_1_Update_CascadeRollupView_Omitted_PreservesExistingValue()
    {
        _service.OneToMany["devkit_account_contact"].CascadeConfiguration.RollupView = CascadeType.Cascade;

        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_contact",
            cascade_delete: "Restrict");

        Assert.IsFalse(result.IsError == true, Text(result));
        var updated = (OneToManyRelationshipMetadata)_service.LastUpdateRequest!.Relationship;
        Assert.AreEqual(CascadeType.Cascade, updated.CascadeConfiguration.RollupView);
        Assert.AreEqual(CascadeType.Restrict, updated.CascadeConfiguration.Delete);
    }

    [TestMethod]
    public void L239_1_Update_CascadeRollupView_Only_DoesNotOverwriteOtherCascades()
    {
        var rel = _service.OneToMany["devkit_account_contact"];
        rel.CascadeConfiguration.Assign = CascadeType.Cascade;
        rel.CascadeConfiguration.Delete = CascadeType.Restrict;
        rel.CascadeConfiguration.RollupView = CascadeType.NoCascade;

        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_contact",
            cascade_rollup_view: "Cascade");

        Assert.IsFalse(result.IsError == true, Text(result));
        var updated = (OneToManyRelationshipMetadata)_service.LastUpdateRequest!.Relationship;
        Assert.AreEqual(CascadeType.Cascade, updated.CascadeConfiguration.RollupView);
        Assert.AreEqual(CascadeType.Cascade, updated.CascadeConfiguration.Assign);
        Assert.AreEqual(CascadeType.Restrict, updated.CascadeConfiguration.Delete);
    }

    // ─────────────────────────────────────────────────────────────────────
    // L240.1: UseLabel + menu_label by LCID
    // ─────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void L240_1_Create1N_UseLabel_MissingMenuLabel_BlockedWithZeroWrites()
    {
        var result = NewTool().manage_relationship(
            action: "create_1n",
            referenced_entity: "account",
            referencing_entity: "contact",
            solution_name: "TestSolution",
            menu_behavior: "UseLabel");

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "menu_label");
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public void L240_1_Create1N_UseLabel_WithLabelAndLcid_SetsLocalizedLabel()
    {
        var result = NewTool().manage_relationship(
            action: "create_1n",
            referenced_entity: "account",
            referencing_entity: "contact",
            solution_name: "TestSolution",
            menu_behavior: "UseLabel",
            menu_label: "Liên hệ phụ thuộc",
            menu_label_lcid: 1066);

        Assert.IsFalse(result.IsError == true, Text(result));
        var menu = _service.LastCreateOneToManyRequest!.OneToManyRelationship.AssociatedMenuConfiguration;
        Assert.AreEqual(AssociatedMenuBehavior.UseLabel, menu.Behavior);
        Assert.IsNotNull(menu.Label);
        var loc = menu.Label.LocalizedLabels.Single(l => l.LanguageCode == 1066);
        Assert.AreEqual("Liên hệ phụ thuộc", loc.Label);
    }

    [TestMethod]
    public void L240_1_Update_UseLabel_MissingMenuLabel_BlockedWithZeroWrites()
    {
        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_contact",
            menu_behavior: "UseLabel");

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "menu_label");
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public void L240_1_Update_UseLabel_WithDefaultLcid1033_SetsLabel()
    {
        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_contact",
            menu_behavior: "UseLabel",
            menu_label: "Related Contacts");

        Assert.IsFalse(result.IsError == true, Text(result));
        var updated = (OneToManyRelationshipMetadata)_service.LastUpdateRequest!.Relationship;
        Assert.AreEqual(AssociatedMenuBehavior.UseLabel, updated.AssociatedMenuConfiguration.Behavior);
        Assert.AreEqual("Related Contacts", updated.AssociatedMenuConfiguration.Label.LocalizedLabels.Single(l => l.LanguageCode == 1033).Label);
    }

    // ─────────────────────────────────────────────────────────────────────
    // L240.2: is_hierarchical (bool? explicit false vs omitted null)
    // ─────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void L240_2_Update_IsHierarchical_TrueToFalse_SendsExplicitFalse()
    {
        var selfRel = MakeOneToMany("devkit_account_account", "account", "account", isHierarchical: true);
        _service.OneToMany["devkit_account_account"] = selfRel;

        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_account",
            is_hierarchical: false);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(1, _service.UpdateRelationships);
        var updated = (OneToManyRelationshipMetadata)_service.LastUpdateRequest!.Relationship;
        Assert.AreEqual(false, updated.IsHierarchical);
    }

    [TestMethod]
    public void L240_2_Update_IsHierarchical_OmittedNull_PreservesExistingTrue()
    {
        var selfRel = MakeOneToMany("devkit_account_account", "account", "account", isHierarchical: true);
        _service.OneToMany["devkit_account_account"] = selfRel;

        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_account",
            menu_group: "Sales");

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(1, _service.UpdateRelationships);
        var updated = (OneToManyRelationshipMetadata)_service.LastUpdateRequest!.Relationship;
        Assert.AreEqual(true, updated.IsHierarchical);
    }

    // ─────────────────────────────────────────────────────────────────────
    // L240.3: N:N AssociatedMenuConfiguration (entity1_menu / entity2_menu + self-ref)
    // ─────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void L240_3_CreateNN_WithEntityMenus_SetsBothSides()
    {
        var result = NewTool().manage_relationship(
            action: "create_nn",
            entity1: "account",
            entity2: "contact",
            solution_name: "TestSolution",
            entity1_menu: "{\"behavior\":\"UseLabel\",\"group\":\"Sales\",\"order\":10100,\"label\":\"Partner Accounts\",\"lcid\":1033}",
            entity2_menu: "{\"behavior\":\"DoNotDisplay\",\"group\":\"Service\",\"order\":10200}");

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsNotNull(_service.LastCreateManyToManyRequest);
        var mtm = _service.LastCreateManyToManyRequest.ManyToManyRelationship;
        Assert.AreEqual("account", mtm.Entity1LogicalName);
        Assert.AreEqual("contact", mtm.Entity2LogicalName);
        Assert.AreEqual(AssociatedMenuBehavior.UseLabel, mtm.Entity1AssociatedMenuConfiguration.Behavior);
        Assert.AreEqual(AssociatedMenuGroup.Sales, mtm.Entity1AssociatedMenuConfiguration.Group);
        Assert.AreEqual(10100, mtm.Entity1AssociatedMenuConfiguration.Order);
        Assert.AreEqual("Partner Accounts", mtm.Entity1AssociatedMenuConfiguration.Label.LocalizedLabels.Single(l => l.LanguageCode == 1033).Label);
        Assert.AreEqual(AssociatedMenuBehavior.DoNotDisplay, mtm.Entity2AssociatedMenuConfiguration.Behavior);
        Assert.AreEqual(AssociatedMenuGroup.Service, mtm.Entity2AssociatedMenuConfiguration.Group);
        Assert.AreEqual(10200, mtm.Entity2AssociatedMenuConfiguration.Order);
    }

    [TestMethod]
    public void L240_3_CreateNN_UseLabelWithoutLabel_BlockedWithZeroWrites()
    {
        var result = NewTool().manage_relationship(
            action: "create_nn",
            entity1: "account",
            entity2: "contact",
            solution_name: "TestSolution",
            entity1_menu: "{\"behavior\":\"UseLabel\"}");

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "label");
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public void L240_3_Update_NN_Entity1Menu_PreservesEntity2MenuAndEntityRoles()
    {
        var mtm = _service.ManyToMany["devkit_account_contact_nn"];
        mtm.Entity2AssociatedMenuConfiguration = new AssociatedMenuConfiguration
        {
            Behavior = AssociatedMenuBehavior.UseLabel,
            Group = AssociatedMenuGroup.Marketing,
            Order = 10500,
            Label = new Label("Keep Entity2 Label", 1033)
        };

        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_contact_nn",
            entity1_menu: "{\"behavior\":\"UseLabel\",\"group\":\"Sales\",\"order\":10150,\"label\":\"Updated Accounts\",\"lcid\":1033}");

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(1, _service.UpdateRelationships);
        var updated = (ManyToManyRelationshipMetadata)_service.LastUpdateRequest!.Relationship;

        // Entity roles NOT swapped
        Assert.AreEqual("account", updated.Entity1LogicalName);
        Assert.AreEqual("contact", updated.Entity2LogicalName);

        // Entity1 updated
        Assert.AreEqual(AssociatedMenuBehavior.UseLabel, updated.Entity1AssociatedMenuConfiguration.Behavior);
        Assert.AreEqual(AssociatedMenuGroup.Sales, updated.Entity1AssociatedMenuConfiguration.Group);
        Assert.AreEqual(10150, updated.Entity1AssociatedMenuConfiguration.Order);
        Assert.AreEqual("Updated Accounts", updated.Entity1AssociatedMenuConfiguration.Label.LocalizedLabels.Single(l => l.LanguageCode == 1033).Label);

        // Entity2 preserved intact
        Assert.AreEqual(AssociatedMenuBehavior.UseLabel, updated.Entity2AssociatedMenuConfiguration.Behavior);
        Assert.AreEqual(AssociatedMenuGroup.Marketing, updated.Entity2AssociatedMenuConfiguration.Group);
        Assert.AreEqual(10500, updated.Entity2AssociatedMenuConfiguration.Order);
        Assert.AreEqual("Keep Entity2 Label", updated.Entity2AssociatedMenuConfiguration.Label.LocalizedLabels.Single(l => l.LanguageCode == 1033).Label);
    }

    [TestMethod]
    public void L240_3_Update_NN_SelfReferencing_AmbiguousTableName_BlockedWithZeroWrites()
    {
        _service.ManyToMany["devkit_account_account_nn"] = MakeManyToMany("devkit_account_account_nn", "account", "account");

        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_account_nn",
            menu_behavior: "UseLabel",
            menu_label: "Peers",
            menu_side: "account");

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "Ambiguous side");
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public void L240_3_Update_NN_SelfReferencing_ExplicitEntity1Menu_PreservesEntity2AndLcidLabels()
    {
        var selfNn = MakeManyToMany("devkit_account_account_nn", "account", "account");
        selfNn.Entity1AssociatedMenuConfiguration.Behavior = AssociatedMenuBehavior.UseLabel;
        selfNn.Entity1AssociatedMenuConfiguration.Label = new Label("English Peers", 1033);
        selfNn.Entity2AssociatedMenuConfiguration.Behavior = AssociatedMenuBehavior.UseLabel;
        selfNn.Entity2AssociatedMenuConfiguration.Label = new Label("Side 2 Fixed", 1033);
        _service.ManyToMany["devkit_account_account_nn"] = selfNn;

        var result = NewTool().manage_relationship(
            action: "update",
            relationship_name: "devkit_account_account_nn",
            entity1_menu: "{\"label\":\"Đối tác\",\"lcid\":1066}");

        Assert.IsFalse(result.IsError == true, Text(result));
        var updated = (ManyToManyRelationshipMetadata)_service.LastUpdateRequest!.Relationship;

        // Entity1 keeps 1033 and adds 1066
        Assert.AreEqual("English Peers", updated.Entity1AssociatedMenuConfiguration.Label.LocalizedLabels.Single(l => l.LanguageCode == 1033).Label);
        Assert.AreEqual("Đối tác", updated.Entity1AssociatedMenuConfiguration.Label.LocalizedLabels.Single(l => l.LanguageCode == 1066).Label);

        // Entity2 completely untouched
        Assert.AreEqual("Side 2 Fixed", updated.Entity2AssociatedMenuConfiguration.Label.LocalizedLabels.Single(l => l.LanguageCode == 1033).Label);
        Assert.AreEqual(1, updated.Entity2AssociatedMenuConfiguration.Label.LocalizedLabels.Count);
    }

    // ─────────────────────────────────────────────────────────────────────
    // L240.4: delete snapshot + undo (1:N, N:N, partial, dry_run, cancel, host)
    // ─────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void L240_4_Delete_DryRun_DoesNotWriteBackupOrDelete()
    {
        var result = NewTool(dryRun: true).manage_relationship(
            action: "delete",
            relationship_name: "devkit_account_contact");

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "[DryRun]");
        Assert.AreEqual(0, _service.TotalWrites);
        var backupFiles = Directory.GetFiles(_tempWorkspace, "*.json", SearchOption.AllDirectories);
        Assert.AreEqual(0, backupFiles.Length);
    }

    [TestMethod]
    public void L240_4_Delete_And_Undo_OneToMany_RestoresOnlyExistingEndpointLinksAndMarksPartial()
    {
        var parentOk = Guid.NewGuid();
        var childOk = Guid.NewGuid();
        var parentDeleted = Guid.NewGuid();
        var childOrphan = Guid.NewGuid();

        _service.ExistingRecords[("account", parentOk)] = new Entity("account", parentOk);
        _service.ExistingRecords[("contact", childOk)] = new Entity("contact", childOk)
        {
            ["devkit_accountid"] = new EntityReference("account", parentOk)
        };
        _service.ExistingRecords[("contact", childOrphan)] = new Entity("contact", childOrphan)
        {
            ["devkit_accountid"] = new EntityReference("account", parentDeleted)
        };
        // Note: parentDeleted does NOT exist in ExistingRecords -> link must be skipped on undo!

        var delResult = NewTool().manage_relationship(
            action: "delete",
            relationship_name: "devkit_account_contact");

        Assert.IsFalse(delResult.IsError == true, Text(delResult));
        var delJson = delResult.StructuredContent!.Value;
        var backupPath = delJson.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath), $"Expected backup file at '{backupPath}'");
        Assert.AreEqual(2, delJson.GetProperty("linksCaptured").GetInt32());

        // Now undo
        var undoResult = NewTool().manage_relationship(
            action: "undo",
            backup_path: backupPath);

        StringAssert.StartsWith(Text(undoResult), "[Partial]");
        var undoJson = undoResult.StructuredContent!.Value;
        Assert.AreEqual("partial", undoJson.GetProperty("status").GetString());
        Assert.IsTrue(undoJson.GetProperty("metadataIdChanged").GetBoolean());
        Assert.AreEqual(1, undoJson.GetProperty("restoredLinks").GetInt32());
        Assert.AreEqual(1, undoJson.GetProperty("skippedMissingEndpointLinks").GetInt32());

        // Only the valid childOk -> parentOk link should be updated
        Assert.AreEqual(1, _service.UpdateRecordRequests.Count);
        Assert.AreEqual(childOk, _service.UpdateRecordRequests[0].Target.Id);
        Assert.AreEqual(parentOk, _service.UpdateRecordRequests[0].Target.GetAttributeValue<EntityReference>("devkit_accountid").Id);
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public async Task L240_4_Delete_And_Undo_ManyToMany_RestoresAllValidLinksWithAssociate(bool? publish, bool fail)
    {
        var acc1 = Guid.NewGuid();
        var con1 = Guid.NewGuid();
        _service.ExistingRecords[("account", acc1)] = new Entity("account", acc1);
        _service.ExistingRecords[("contact", con1)] = new Entity("contact", con1);
        _service.IntersectRows["devkit_account_contact_nn"] = new List<Entity>
        {
            new Entity("devkit_account_contact_nn", Guid.NewGuid())
            {
                ["accountid"] = acc1,
                ["contactid"] = con1
            }
        };

        var delResult = NewTool(environmentHost: "test.crm.dynamics.com").manage_relationship(
            action: "delete",
            relationship_name: "devkit_account_contact_nn");
        Assert.IsFalse(delResult.IsError == true, Text(delResult));
        var backupPath = delResult.StructuredContent!.Value.GetProperty("backupPath").GetString()!;

        var before = _service.Publishes;
        using var workspace = DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.WorkspaceFolderHelper.OverrideCurrentDirectory(_tempWorkspace);
        _service.FailPublish = fail;
        var router = new ManageSchemaTool(Infrastructure.DraftFixture.Resolver(_service));
        var payload = new System.Text.Json.Nodes.JsonObject { ["backup_path"] = backupPath };
        if (publish.HasValue) payload["publish"] = publish.Value;
        var undoResult = await router.InvokeAsync(resource: "relationship", action: "undo", payload: payload);
        Assert.AreEqual(fail, undoResult.IsError == true, Text(undoResult));
        var undoJson = undoResult.StructuredContent!.Value;
        Assert.AreEqual(fail ? "partial" : "undone", undoJson.GetProperty("status").GetString());
        Assert.AreEqual(publish != false && !fail, undoJson.GetProperty("published").GetBoolean());
        Assert.AreEqual(before + (publish == false ? 0 : 1), _service.Publishes);
        Assert.IsTrue(undoJson.GetProperty("metadataIdChanged").GetBoolean());
        Assert.AreEqual(1, undoJson.GetProperty("restoredLinks").GetInt32());
        Assert.AreEqual(0, undoJson.GetProperty("skippedMissingEndpointLinks").GetInt32());
        Assert.AreEqual(1, _service.AssociateRequests.Count);
        Assert.AreEqual("devkit_account_contact_nn", _service.AssociateRequests[0].Relationship.SchemaName);
        Assert.AreEqual(acc1, _service.AssociateRequests[0].Target.Id);
        Assert.AreEqual(con1, _service.AssociateRequests[0].RelatedEntities[0].Id);
    }

    [TestMethod]
    public void L240_4_Undo_SnapshotMissingLinkData_ReturnsPartialAndNeverFullRestore()
    {
        var backupPath = Path.Combine(_tempWorkspace, "manual-no-links.relationship.json");
        var envelope = new
        {
            schemaVersion = 2,
            tool = "manage_schema",
            resource = "relationship",
            action = "delete",
            environment = "unit",
            environmentHost = "org-unit.crm.dynamics.com",
            backedUpAtUtc = DateTimeOffset.UtcNow,
            objectId = Guid.NewGuid().ToString("D"),
            objectName = "devkit_account_contact",
            undoSupported = true,
            data = new
            {
                action = "delete",
                relationshipName = "devkit_account_contact",
                relationshipType = "OneToMany",
                metadataId = Guid.NewGuid().ToString("D"),
                oneToMany = new
                {
                    schemaName = "devkit_account_contact",
                    referencedEntity = "account",
                    referencingEntity = "contact",
                    referencingAttribute = "devkit_accountid",
                    isHierarchical = false
                }
                // Intentionally omitting linkSnapshot!
            }
        };
        File.WriteAllText(backupPath, JsonSerializer.Serialize(envelope));

        var undoResult = NewTool().manage_relationship(
            action: "undo",
            backup_path: backupPath);

        StringAssert.StartsWith(Text(undoResult), "[Partial]");
        var undoJson = undoResult.StructuredContent!.Value;
        Assert.AreEqual("partial", undoJson.GetProperty("status").GetString());
        Assert.IsTrue(undoJson.GetProperty("metadataIdChanged").GetBoolean());
        StringAssert.Contains(Text(undoResult), "Link data incomplete");
    }

    [TestMethod]
    public void L240_4_Undo_DryRun_And_CancelledConfirmation_ZeroWrites()
    {
        var delResult = NewTool().manage_relationship(action: "delete", relationship_name: "devkit_account_contact");
        var backupPath = delResult.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        var writesAfterDelete = _service.TotalWrites;

        // DryRun -> 0 writes
        var dryUndo = NewTool(dryRun: true).manage_relationship(action: "undo", backup_path: backupPath);
        Assert.IsFalse(dryUndo.IsError == true, Text(dryUndo));
        StringAssert.Contains(Text(dryUndo), "[DryRun]");
        Assert.AreEqual(writesAfterDelete, _service.TotalWrites);

        // Cancelled confirmation -> 0 writes
        var cancelUndo = NewTool(
            dryRun: false,
            bypassElicitation: false,
            askUser: (_, _) => Task.FromResult(new ElicitResult { Action = "cancel" }))
            .manage_relationship(action: "undo", backup_path: backupPath);
        Assert.IsFalse(cancelUndo.IsError == true, Text(cancelUndo));
        Assert.AreEqual("confirmation_declined", cancelUndo.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(writesAfterDelete, _service.TotalWrites);
    }

    [TestMethod]
    public void L240_4_Undo_CrossEnvironmentHostMismatch_BlockedWithZeroWrites()
    {
        var delResult = NewTool(environmentHost: "org-prod.crm.dynamics.com")
            .manage_relationship(action: "delete", relationship_name: "devkit_account_contact");
        var backupPath = delResult.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        var writesAfterDelete = _service.TotalWrites;

        var undoResult = NewTool(environmentHost: "org-dev.crm.dynamics.com")
            .manage_relationship(action: "undo", backup_path: backupPath);

        Assert.IsTrue(undoResult.IsError == true, Text(undoResult));
        StringAssert.Contains(Text(undoResult), "Cross-environment undo blocked");
        Assert.AreEqual(writesAfterDelete, _service.TotalWrites);
    }

    // ─────────────────────────────────────────────────────────────────────
    // Helpers & Minimal Fake IOrganizationService
    // ─────────────────────────────────────────────────────────────────────

    private static OneToManyRelationshipMetadata MakeOneToMany(
        string schemaName, string referenced, string referencing,
        bool isHierarchical = false)
    {
        var rel = new OneToManyRelationshipMetadata
        {
            MetadataId = Guid.NewGuid(),
            SchemaName = schemaName,
            ReferencedEntity = referenced,
            ReferencedAttribute = $"{referenced}id",
            ReferencingEntity = referencing,
            ReferencingAttribute = $"devkit_{referenced}id",
            IsHierarchical = isHierarchical,
            CascadeConfiguration = new CascadeConfiguration
            {
                Assign = CascadeType.NoCascade,
                Delete = CascadeType.RemoveLink,
                Merge = CascadeType.NoCascade,
                Reparent = CascadeType.NoCascade,
                Share = CascadeType.NoCascade,
                Unshare = CascadeType.NoCascade,
                RollupView = CascadeType.NoCascade
            },
            AssociatedMenuConfiguration = new AssociatedMenuConfiguration
            {
                Behavior = AssociatedMenuBehavior.UseCollectionName,
                Group = AssociatedMenuGroup.Details,
                Order = 10000
            }
        };
        SetProp(rel, nameof(RelationshipMetadataBase.IsCustomRelationship), true);
        SetProp(rel, nameof(RelationshipMetadataBase.IsManaged), false);
        return rel;
    }

    private static ManyToManyRelationshipMetadata MakeManyToMany(string schemaName, string entity1, string entity2)
    {
        var rel = new ManyToManyRelationshipMetadata
        {
            MetadataId = Guid.NewGuid(),
            SchemaName = schemaName,
            Entity1LogicalName = entity1,
            Entity2LogicalName = entity2,
            Entity1IntersectAttribute = $"{entity1}id",
            Entity2IntersectAttribute = $"{entity2}id",
            IntersectEntityName = schemaName,
            Entity1AssociatedMenuConfiguration = new AssociatedMenuConfiguration
            {
                Behavior = AssociatedMenuBehavior.UseCollectionName,
                Group = AssociatedMenuGroup.Details,
                Order = 10000
            },
            Entity2AssociatedMenuConfiguration = new AssociatedMenuConfiguration
            {
                Behavior = AssociatedMenuBehavior.UseCollectionName,
                Group = AssociatedMenuGroup.Details,
                Order = 10000
            }
        };
        SetProp(rel, nameof(RelationshipMetadataBase.IsCustomRelationship), true);
        SetProp(rel, nameof(RelationshipMetadataBase.IsManaged), false);
        return rel;
    }

    private static void SetProp(object target, string propName, object value) =>
        target.GetType().GetProperty(propName)!.SetValue(target, value);

    private sealed class FakeRelationshipOrgService : IOrganizationService
    {
        private readonly Guid _publisherId = Guid.NewGuid();
        public readonly List<EntityMetadata> Entities = new();
        public readonly Dictionary<string, OneToManyRelationshipMetadata> OneToMany = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, ManyToManyRelationshipMetadata> ManyToMany = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<(string Entity, Guid Id), Entity> ExistingRecords = new();
        public readonly Dictionary<string, List<Entity>> IntersectRows = new(StringComparer.OrdinalIgnoreCase);

        public CreateOneToManyRequest? LastCreateOneToManyRequest;
        public CreateManyToManyRequest? LastCreateManyToManyRequest;
        public UpdateRelationshipRequest? LastUpdateRequest;
        public readonly List<UpdateRequest> UpdateRecordRequests = new();
        public readonly List<AssociateRequest> AssociateRequests = new();

        public int CreateRelationships;
        public int UpdateRelationships;
        public int DeleteRelationships;
        public int Publishes;
        public bool FailPublish;
        public int TotalWrites => CreateRelationships + UpdateRelationships + DeleteRelationships + UpdateRecordRequests.Count + AssociateRequests.Count;

        public FakeRelationshipOrgService()
        {
            Entities.Add(MakeEntity("account", "Account"));
            Entities.Add(MakeEntity("contact", "Contact"));
            OneToMany["devkit_account_contact"] = MakeOneToMany("devkit_account_contact", "account", "contact");
            ManyToMany["devkit_account_contact_nn"] = MakeManyToMany("devkit_account_contact_nn", "account", "contact");
        }

        private static EntityMetadata MakeEntity(string logical, string display)
        {
            var e = new EntityMetadata { MetadataId = Guid.NewGuid(), LogicalName = logical, SchemaName = display };
            SetProp(e, nameof(EntityMetadata.DisplayName), new Label(display, 1033));
            return e;
        }

        public Guid Create(Entity entity) => Guid.NewGuid();

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            if (string.Equals(entityName, "publisher", StringComparison.OrdinalIgnoreCase) && id == _publisherId)
            {
                return new Entity("publisher", _publisherId)
                {
                    ["uniquename"] = "devkitpub",
                    ["customizationprefix"] = "devkit"
                };
            }
            if (ExistingRecords.TryGetValue((entityName.ToLowerInvariant(), id), out var found))
                return found;
            throw new InvalidOperationException($"0x80040217: {entityName} with Id = {id} does not exist.");
        }

        public void Update(Entity entity) { }
        public void Delete(string entityName, Guid id) { }
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is QueryExpression qe)
            {
                if (string.Equals(qe.EntityName, "organization", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection(new List<Entity> { new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } });

                if (string.Equals(qe.EntityName, "solution", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection(new List<Entity>
                    {
                        new Entity("solution", Guid.NewGuid())
                        {
                            ["uniquename"] = "TestSolution",
                            ["friendlyname"] = "Test Solution",
                            ["ismanaged"] = false,
                            ["publisherid"] = new EntityReference("publisher", _publisherId)
                        }
                    });

                if (string.Equals(qe.EntityName, "publisher", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection(new List<Entity>
                    {
                        new Entity("publisher", _publisherId)
                        {
                            ["uniquename"] = "devkitpub",
                            ["customizationprefix"] = "devkit"
                        }
                    });

                if (IntersectRows.TryGetValue(qe.EntityName, out var rows))
                    return new EntityCollection(rows);

                var matched = ExistingRecords
                    .Where(kv => string.Equals(kv.Key.Entity, qe.EntityName, StringComparison.OrdinalIgnoreCase))
                    .Select(kv => kv.Value)
                    .ToList();
                return new EntityCollection(matched);
            }

            return new EntityCollection();
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            switch (request)
            {
                case PublishXmlRequest:
                    Publishes++;
                    if (FailPublish) throw new InvalidOperationException("Publish fault");
                    return new OrganizationResponse();
                case RetrieveAllEntitiesRequest:
                {
                    var resp = new RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = Entities.ToArray();
                    return resp;
                }
                case RetrieveEntityRequest re:
                {
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = Entities.FirstOrDefault(e => string.Equals(e.LogicalName, re.LogicalName, StringComparison.OrdinalIgnoreCase))
                        ?? MakeEntity(re.LogicalName, re.LogicalName);
                    return resp;
                }
                case RetrieveAttributeRequest ra:
                {
                    var resp = new RetrieveAttributeResponse();
                    var attr = new LookupAttributeMetadata
                    {
                        MetadataId = Guid.NewGuid(),
                        LogicalName = ra.LogicalName,
                        SchemaName = ra.LogicalName,
                        DisplayName = new Label("Account Lookup", 1033),
                        RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
                    };
                    resp.Results["AttributeMetadata"] = attr;
                    return resp;
                }
                case RetrieveRelationshipRequest rr:
                {
                    Assert.IsTrue(rr.RetrieveAsIfPublished);
                    var resp = new RetrieveRelationshipResponse();
                    if (OneToMany.TryGetValue(rr.Name, out var otm))
                        resp.Results["RelationshipMetadata"] = otm;
                    else if (ManyToMany.TryGetValue(rr.Name, out var mtm))
                        resp.Results["RelationshipMetadata"] = mtm;
                    else
                        throw new InvalidOperationException($"0x80040217: Relationship {rr.Name} does not exist");
                    return resp;
                }
                case CreateOneToManyRequest create1N:
                {
                    LastCreateOneToManyRequest = create1N;
                    CreateRelationships++;
                    var resp = new CreateOneToManyResponse();
                    resp.Results["relationshipid"] = Guid.NewGuid();
                    return resp;
                }
                case CreateManyToManyRequest createNN:
                {
                    LastCreateManyToManyRequest = createNN;
                    CreateRelationships++;
                    var resp = new CreateManyToManyResponse();
                    resp.Results["mmrelationshipid"] = Guid.NewGuid();
                    return resp;
                }
                case UpdateRelationshipRequest updateRel:
                {
                    LastUpdateRequest = updateRel;
                    UpdateRelationships++;
                    return new UpdateRelationshipResponse();
                }
                case DeleteRelationshipRequest:
                {
                    DeleteRelationships++;
                    return new DeleteRelationshipResponse();
                }
                case RetrieveDependenciesForDeleteRequest:
                {
                    var resp = new RetrieveDependenciesForDeleteResponse();
                    resp.Results["EntityCollection"] = new EntityCollection();
                    return resp;
                }
                case UpdateRequest upd:
                {
                    UpdateRecordRequests.Add(upd);
                    return new UpdateResponse();
                }
                case AssociateRequest assoc:
                {
                    AssociateRequests.Add(assoc);
                    return new AssociateResponse();
                }
                default:
                    return new OrganizationResponse();
            }
        }
    }
}
