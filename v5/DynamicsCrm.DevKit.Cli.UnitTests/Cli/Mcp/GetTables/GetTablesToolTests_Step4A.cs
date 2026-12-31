#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetTables;

[TestClass]
public sealed class GetTablesToolTests_Step4A
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _draftEntities = null!;
    private List<EntityMetadata> _publishedEntities = null!;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _draftEntities = new List<EntityMetadata>();
        _publishedEntities = new List<EntityMetadata>();
        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest r => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = (r.RetrieveAsIfPublished ? _draftEntities : _publishedEntities).ToArray() }
            },
            RetrieveEntityRequest r => new RetrieveEntityResponse
            {
                Results =
                {
                    ["EntityMetadata"] = (r.RetrieveAsIfPublished ? _draftEntities : _publishedEntities)
                        .FirstOrDefault(e => e.LogicalName == r.LogicalName)
                        ?? throw new InvalidOperationException($"Unknown entity '{r.LogicalName}'")
                }
            },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private GetTablesTool NewTool() => new(new MetadataService(_fake.Client));

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static void SetProp(EntityMetadata meta, string propertyName, object? value) =>
        typeof(EntityMetadata).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(meta, value);

    private static EntityMetadata CloneBase(string logicalName, string displayName) =>
        TestMetadata.Entity(logicalName, displayName, TestMetadata.String("name", "Name"));

    // ── L255.1: compact and standard remain unchanged ────────────────────────

    [TestMethod]
    [DataRow("compact")]
    [DataRow("standard")]
    public async Task Detail_CompactAndStandard_DoNotEmitFullOnlyTableOptionsOrManagedProperties(string detailLevel)
    {
        var entity = CloneBase("devkit_invoice", "Invoice");
        entity.IsQuickCreateEnabled = true;
        entity.IsArchivalEnabled = false;
        entity.IsCustomizable = new BooleanManagedProperty(true) { CanBeChanged = false };
        _draftEntities.Add(entity);
        _publishedEntities.Add(entity);

        var result = await NewTool().get_tables(entity_name: "devkit_invoice", detail_level: detailLevel);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var table = Structured(result).GetProperty("table");
        Assert.IsFalse(table.TryGetProperty("tableOptions", out _), $"{detailLevel} must not emit tableOptions");
        Assert.IsFalse(table.TryGetProperty("draftTableOptions", out _), $"{detailLevel} must not emit draftTableOptions");
        Assert.IsFalse(table.TryGetProperty("pendingOptionChanges", out _), $"{detailLevel} must not emit pendingOptionChanges");
        Assert.IsFalse(table.TryGetProperty("tableOptionsSource", out _), $"{detailLevel} must not emit tableOptionsSource");
        Assert.IsFalse(table.TryGetProperty("managedProperties", out _), $"{detailLevel} must not emit managedProperties");
    }

    // ── L255.1: full distinguishes false, true, null, and published vs draft ─

    [TestMethod]
    public async Task Detail_Full_DistinguishesFalseTrueNullAndPublishedVsDraft()
    {
        var published = CloneBase("devkit_invoice", "Invoice");
        published.IsQuickCreateEnabled = false;
        published.IsDuplicateDetectionEnabled = new BooleanManagedProperty(true);
        published.IsDocumentManagementEnabled = false;
        published.AutoCreateAccessTeams = null; // missing / unset
        published.IsOneNoteIntegrationEnabled = false;
        published.IsMailMergeEnabled = new BooleanManagedProperty(false);
        published.IsVisibleInMobile = new BooleanManagedProperty(true);
        published.IsVisibleInMobileClient = new BooleanManagedProperty(true);
        published.IsReadOnlyInMobileClient = new BooleanManagedProperty(false);
        published.IsAvailableOffline = false;
        published.IsOfflineInMobileClient = new BooleanManagedProperty(true);
        published.EntityHelpUrlEnabled = true;
        published.EntityHelpUrl = "https://help.example.com/invoice";
        published.IsRetentionEnabled = false;
        published.IsInteractionCentricEnabled = true;
        published.IsAuditEnabled = new BooleanManagedProperty(true);
        SetProp(published, nameof(EntityMetadata.EnforceStateTransitions), (bool?)true);
        published.IconVectorName = null; // missing / unset

        var draft = CloneBase("devkit_invoice", "Invoice");
        draft.MetadataId = published.MetadataId;
        draft.IsQuickCreateEnabled = true; // unpublished draft change!
        draft.IsDuplicateDetectionEnabled = new BooleanManagedProperty(true);
        draft.IsDocumentManagementEnabled = false;
        draft.AutoCreateAccessTeams = null;
        draft.IsOneNoteIntegrationEnabled = false;
        draft.IsMailMergeEnabled = new BooleanManagedProperty(false);
        draft.IsVisibleInMobile = new BooleanManagedProperty(true);
        draft.IsVisibleInMobileClient = new BooleanManagedProperty(true);
        draft.IsReadOnlyInMobileClient = new BooleanManagedProperty(false);
        draft.IsAvailableOffline = false;
        draft.IsOfflineInMobileClient = new BooleanManagedProperty(true);
        draft.EntityHelpUrlEnabled = true;
        draft.EntityHelpUrl = "https://help.example.com/invoice";
        draft.IsRetentionEnabled = false;
        draft.IsInteractionCentricEnabled = true;
        draft.IsAuditEnabled = new BooleanManagedProperty(true);
        SetProp(draft, nameof(EntityMetadata.EnforceStateTransitions), (bool?)true);
        draft.IconVectorName = null;

        _publishedEntities.Add(published);
        _draftEntities.Add(draft);

        var result = await NewTool().get_tables(entity_name: "devkit_invoice", detail_level: "full");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var table = Structured(result).GetProperty("table");
        Assert.AreEqual("published", table.GetProperty("tableOptionsSource").GetString());

        var opts = table.GetProperty("tableOptions");
        Assert.AreEqual(JsonValueKind.False, opts.GetProperty("isQuickCreateEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, opts.GetProperty("isDuplicateDetectionEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.False, opts.GetProperty("isDocumentManagementEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, opts.GetProperty("isAccessTeamsEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.False, opts.GetProperty("isOneNoteIntegrationEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.False, opts.GetProperty("isMailMergeEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, opts.GetProperty("isVisibleInMobile").ValueKind);
        Assert.AreEqual(JsonValueKind.True, opts.GetProperty("isVisibleInMobileClient").ValueKind);
        Assert.AreEqual(JsonValueKind.False, opts.GetProperty("isReadOnlyInMobileClient").ValueKind);
        Assert.AreEqual(JsonValueKind.False, opts.GetProperty("isAvailableOffline").ValueKind);
        Assert.AreEqual(JsonValueKind.True, opts.GetProperty("isMobileOfflineEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, opts.GetProperty("isCustomHelpEnabled").ValueKind);
        Assert.AreEqual("https://help.example.com/invoice", opts.GetProperty("customHelpUrl").GetString());
        Assert.AreEqual(JsonValueKind.False, opts.GetProperty("isRetentionEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, opts.GetProperty("isInteractionCentricEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, opts.GetProperty("isAuditEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, opts.GetProperty("enforceStateTransitions").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, opts.GetProperty("iconVectorName").ValueKind);

        var draftOpts = table.GetProperty("draftTableOptions");
        Assert.AreEqual(JsonValueKind.True, draftOpts.GetProperty("isQuickCreateEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, draftOpts.GetProperty("iconVectorName").ValueKind);

        var pending = table.GetProperty("pendingOptionChanges").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.Contains(pending, "isQuickCreateEnabled");
    }

    // ── L216.2: IconVectorName="" vs null and all 4 icon names ───────────────

    [TestMethod]
    public async Task Detail_Full_PreservesEmptyStringVsNullForAllFourIconNames()
    {
        var account = CloneBase("account", "Account");
        account.IconVectorName = ""; // DEVKITV4 evidence: account has ""
        account.IconSmallName = "dev_/icons/account_16.png";
        account.IconMediumName = "dev_/icons/account_32.png";
        account.IconLargeName = null;

        var invoice = CloneBase("devkit_invoice", "Invoice");
        invoice.IconVectorName = null; // DEVKITV4 evidence: devkit_invoice has null
        invoice.IconSmallName = "";
        invoice.IconMediumName = null;
        invoice.IconLargeName = "dev_/icons/invoice_64.ico";

        _publishedEntities.AddRange([account, invoice]);
        _draftEntities.AddRange([account, invoice]);

        var accResult = await NewTool().get_tables(entity_name: "account", detail_level: "full");
        var accOpts = Structured(accResult).GetProperty("table").GetProperty("tableOptions");
        Assert.AreEqual(JsonValueKind.String, accOpts.GetProperty("iconVectorName").ValueKind);
        Assert.AreEqual("", accOpts.GetProperty("iconVectorName").GetString());
        Assert.AreEqual("dev_/icons/account_16.png", accOpts.GetProperty("iconSmallName").GetString());
        Assert.AreEqual("dev_/icons/account_32.png", accOpts.GetProperty("iconMediumName").GetString());
        Assert.AreEqual(JsonValueKind.Null, accOpts.GetProperty("iconLargeName").ValueKind);

        var invResult = await NewTool().get_tables(entity_name: "devkit_invoice", detail_level: "full");
        var invOpts = Structured(invResult).GetProperty("table").GetProperty("tableOptions");
        Assert.AreEqual(JsonValueKind.Null, invOpts.GetProperty("iconVectorName").ValueKind);
        Assert.AreEqual(JsonValueKind.String, invOpts.GetProperty("iconSmallName").ValueKind);
        Assert.AreEqual("", invOpts.GetProperty("iconSmallName").GetString());
        Assert.AreEqual(JsonValueKind.Null, invOpts.GetProperty("iconMediumName").ValueKind);
        Assert.AreEqual("dev_/icons/invoice_64.ico", invOpts.GetProperty("iconLargeName").GetString());
    }

    // ── L216.4 & L216.5: IsValidForAdvancedFind & ManagedProperties ──────────

    [TestMethod]
    public async Task Detail_Full_ExposesIsValidForAdvancedFindAndManagedPropertiesWithCanBeChanged()
    {
        var account = CloneBase("account", "Account");
        SetProp(account, nameof(EntityMetadata.IsValidForAdvancedFind), (bool?)true);
        account.IsCustomizable = new BooleanManagedProperty(true) { CanBeChanged = false };
        account.CanCreateAttributes = new BooleanManagedProperty(true) { CanBeChanged = true };
        SetProp(account, nameof(EntityMetadata.CanBePrimaryEntityInRelationship), new BooleanManagedProperty(true) { CanBeChanged = false });

        _publishedEntities.Add(account);
        _draftEntities.Add(account);

        var result = await NewTool().get_tables(entity_name: "account", detail_level: "full");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var table = Structured(result).GetProperty("table");
        Assert.AreEqual(JsonValueKind.True, table.GetProperty("tableOptions").GetProperty("isValidForAdvancedFind").ValueKind);

        var managed = table.GetProperty("managedProperties");
        var isCust = managed.GetProperty("IsCustomizable");
        Assert.AreEqual(JsonValueKind.True, isCust.GetProperty("value").ValueKind);
        Assert.AreEqual(JsonValueKind.False, isCust.GetProperty("canBeChanged").ValueKind);
        Assert.IsTrue(isCust.GetProperty("writable").GetBoolean());

        var canCreateAttr = managed.GetProperty("CanCreateAttributes");
        Assert.AreEqual(JsonValueKind.True, canCreateAttr.GetProperty("value").ValueKind);
        Assert.AreEqual(JsonValueKind.True, canCreateAttr.GetProperty("canBeChanged").ValueKind);
        Assert.IsTrue(canCreateAttr.GetProperty("writable").GetBoolean());

        var canBePrimary = managed.GetProperty("CanBePrimaryEntityInRelationship");
        Assert.AreEqual(JsonValueKind.True, canBePrimary.GetProperty("value").ValueKind);
        Assert.AreEqual(JsonValueKind.False, canBePrimary.GetProperty("canBeChanged").ValueKind);
        Assert.IsFalse(canBePrimary.GetProperty("writable").GetBoolean());
    }

    // ── L215.1–L215.6: All 6 flags read accurately and independently ─────────

    [TestMethod]
    public async Task Detail_Full_ReadsHasEmailAddressesDistinctFromIsActivityParty()
    {
        var team = CloneBase("team", "Team");
        team.HasEmailAddresses = true;
        team.IsActivityParty = false;

        var ka = CloneBase("knowledgearticle", "Knowledge Article");
        ka.HasEmailAddresses = false;
        ka.IsActivityParty = true;

        var unknown = CloneBase("devkit_unknown", "Unknown");
        unknown.HasEmailAddresses = null;
        unknown.IsActivityParty = null;

        _publishedEntities.AddRange([team, ka, unknown]);
        _draftEntities.AddRange([team, ka, unknown]);

        var teamOpts = Structured(await NewTool().get_tables(entity_name: "team", detail_level: "full"))
            .GetProperty("table").GetProperty("tableOptions");
        Assert.AreEqual(JsonValueKind.True, teamOpts.GetProperty("hasEmailAddresses").ValueKind);
        Assert.AreEqual(JsonValueKind.False, teamOpts.GetProperty("isActivityParty").ValueKind);

        var kaOpts = Structured(await NewTool().get_tables(entity_name: "knowledgearticle", detail_level: "full"))
            .GetProperty("table").GetProperty("tableOptions");
        Assert.AreEqual(JsonValueKind.False, kaOpts.GetProperty("hasEmailAddresses").ValueKind);
        Assert.AreEqual(JsonValueKind.True, kaOpts.GetProperty("isActivityParty").ValueKind);

        var unkOpts = Structured(await NewTool().get_tables(entity_name: "devkit_unknown", detail_level: "full"))
            .GetProperty("table").GetProperty("tableOptions");
        Assert.AreEqual(JsonValueKind.Null, unkOpts.GetProperty("hasEmailAddresses").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, unkOpts.GetProperty("isActivityParty").ValueKind);
    }

    [TestMethod]
    public async Task Detail_Full_ReadsKnowledgeQueueTeamsExternalChannelsAndArchivalFlags()
    {
        var account = CloneBase("account", "Account");
        account.IsKnowledgeManagementEnabled = false;
        account.IsValidForQueue = new BooleanManagedProperty(false);
        account.AutoRouteToOwnerQueue = false;
        account.IsMSTeamsIntegrationEnabled = false;
        account.IsEnabledForExternalChannels = true;
        account.IsArchivalEnabled = true;
        account.IsRetentionEnabled = false;

        var invoice = CloneBase("devkit_invoice", "Invoice");
        invoice.IsKnowledgeManagementEnabled = null;
        invoice.IsValidForQueue = new BooleanManagedProperty(true);
        invoice.AutoRouteToOwnerQueue = false;
        invoice.IsMSTeamsIntegrationEnabled = false;
        invoice.IsEnabledForExternalChannels = false;
        invoice.IsArchivalEnabled = null;
        invoice.IsRetentionEnabled = true;

        _publishedEntities.AddRange([account, invoice]);
        _draftEntities.AddRange([account, invoice]);

        var accOpts = Structured(await NewTool().get_tables(entity_name: "account", detail_level: "full"))
            .GetProperty("table").GetProperty("tableOptions");
        Assert.AreEqual(JsonValueKind.False, accOpts.GetProperty("isKnowledgeManagementEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.False, accOpts.GetProperty("isValidForQueue").ValueKind);
        Assert.AreEqual(JsonValueKind.False, accOpts.GetProperty("autoRouteToOwnerQueue").ValueKind);
        Assert.AreEqual(JsonValueKind.False, accOpts.GetProperty("isMsTeamsIntegrationEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, accOpts.GetProperty("isEnabledForExternalChannels").ValueKind);
        Assert.AreEqual(JsonValueKind.True, accOpts.GetProperty("isArchivalEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.False, accOpts.GetProperty("isRetentionEnabled").ValueKind);

        var invOpts = Structured(await NewTool().get_tables(entity_name: "devkit_invoice", detail_level: "full"))
            .GetProperty("table").GetProperty("tableOptions");
        Assert.AreEqual(JsonValueKind.Null, invOpts.GetProperty("isKnowledgeManagementEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, invOpts.GetProperty("isValidForQueue").ValueKind);
        Assert.AreEqual(JsonValueKind.False, invOpts.GetProperty("autoRouteToOwnerQueue").ValueKind);
        Assert.AreEqual(JsonValueKind.False, invOpts.GetProperty("isMsTeamsIntegrationEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.False, invOpts.GetProperty("isEnabledForExternalChannels").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, invOpts.GetProperty("isArchivalEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, invOpts.GetProperty("isRetentionEnabled").ValueKind);
    }
}
