#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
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
using System.Reflection;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageRelationship;

/// <summary>
/// DEVKIT-MAPPING-001 (L238.1 / L576.1) unit tests for <see cref="AttributeMapOperations"/>.
/// </summary>
[TestClass]
public sealed class ManageRelationshipToolTests_AttributeMap
{
    private FakeAttributeMapOrgService _service = null!;
    private Guid _accountToContactEntityMapId;
    private Guid _existingSystemMapId;
    private Guid _existingManagedMapId;
    private Guid _existingCustomMapId;

    [TestInitialize]
    public void Setup()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _service = new FakeAttributeMapOrgService();

        _accountToContactEntityMapId = Guid.NewGuid();
        _service.EntityMaps[_accountToContactEntityMapId] = new Entity("entitymap", _accountToContactEntityMapId)
        {
            ["entitymapid"] = _accountToContactEntityMapId,
            ["sourceentityname"] = "account",
            ["targetentityname"] = "contact",
            ["ismanaged"] = false
        };

        _existingSystemMapId = Guid.NewGuid();
        _service.AttributeMaps[_existingSystemMapId] = new Entity("attributemap", _existingSystemMapId)
        {
            ["attributemapid"] = _existingSystemMapId,
            ["entitymapid"] = new EntityReference("entitymap", _accountToContactEntityMapId),
            ["sourceattributename"] = "transactioncurrencyid",
            ["targetattributename"] = "transactioncurrencyid",
            ["issystem"] = true,
            ["ismanaged"] = true
        };

        _existingManagedMapId = Guid.NewGuid();
        _service.AttributeMaps[_existingManagedMapId] = new Entity("attributemap", _existingManagedMapId)
        {
            ["attributemapid"] = _existingManagedMapId,
            ["entitymapid"] = new EntityReference("entitymap", _accountToContactEntityMapId),
            ["sourceattributename"] = "telephone1",
            ["targetattributename"] = "telephone1",
            ["issystem"] = false,
            ["ismanaged"] = true
        };

        _existingCustomMapId = Guid.NewGuid();
        _service.AttributeMaps[_existingCustomMapId] = new Entity("attributemap", _existingCustomMapId)
        {
            ["attributemapid"] = _existingCustomMapId,
            ["entitymapid"] = new EntityReference("entitymap", _accountToContactEntityMapId),
            ["sourceattributename"] = "address1_country",
            ["targetattributename"] = "address1_country",
            ["issystem"] = false,
            ["ismanaged"] = false
        };

        _service.Entities["account"] = BuildAccountMetadata();
        _service.Entities["contact"] = BuildContactMetadata();
    }

    private ConnectionBundle NewConn(bool dryRun = false, bool bypassElicitation = true) =>
        new("unit", null!, dryRun, null, _service, null!, null!, null!, null!, bypassElicitation: bypassElicitation);

    private static string Text(CallToolResult result) =>
        result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.IsTrue(result.StructuredContent.HasValue, $"Expected StructuredContent. Text: {Text(result)}");
        return result.StructuredContent!.Value;
    }

    private static McpPayload Payload(JsonObject? obj = null) => McpPayload.From(obj);

    // ─────────────────────────────────────────────────────────────────────
    // LIST & DETAIL
    // ─────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L238_1_List_ExcludesSystemByDefault_AndIncludesWhenRequested()
    {
        var defaultResult = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "list",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject { ["target_entity"] = "contact" }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(defaultResult.IsError == true, Text(defaultResult));
        var defaultJson = Structured(defaultResult);
        Assert.AreEqual(2, defaultJson.GetProperty("totalCount").GetInt32());
        var defaultMaps = defaultJson.GetProperty("attributeMaps").EnumerateArray().ToList();
        Assert.IsTrue(defaultMaps.All(m => !m.GetProperty("isSystem").GetBoolean()));

        var includeSystemResult = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "list",
            entityName: null,
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["source_entity"] = "account",
                ["target_entity"] = "contact",
                ["include_system"] = true
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(includeSystemResult.IsError == true, Text(includeSystemResult));
        var incJson = Structured(includeSystemResult);
        Assert.AreEqual(3, incJson.GetProperty("totalCount").GetInt32());
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public async Task L238_1_Detail_ByIdAndByAttributePair_ReturnsExpectedFields()
    {
        var byId = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "detail",
            entityName: null,
            name: _existingCustomMapId.ToString("D"),
            solutionName: null,
            payload: Payload(),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(byId.IsError == true, Text(byId));
        var byIdJson = Structured(byId);
        Assert.AreEqual(_existingCustomMapId, byIdJson.GetProperty("attributeMapId").GetGuid());
        Assert.AreEqual(_accountToContactEntityMapId, byIdJson.GetProperty("entityMapId").GetGuid());
        Assert.AreEqual("account", byIdJson.GetProperty("sourceEntity").GetString());
        Assert.AreEqual("contact", byIdJson.GetProperty("targetEntity").GetString());
        Assert.AreEqual("address1_country", byIdJson.GetProperty("sourceAttribute").GetString());
        Assert.AreEqual("address1_country", byIdJson.GetProperty("targetAttribute").GetString());
        Assert.IsFalse(byIdJson.GetProperty("isSystem").GetBoolean());
        Assert.IsFalse(byIdJson.GetProperty("isManaged").GetBoolean());

        var byPair = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "detail",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "telephone1",
                ["target_attribute"] = "telephone1"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(byPair.IsError == true, Text(byPair));
        var byPairJson = Structured(byPair);
        Assert.AreEqual(_existingManagedMapId, byPairJson.GetProperty("attributeMapId").GetGuid());
        Assert.IsTrue(byPairJson.GetProperty("isManaged").GetBoolean());
        Assert.AreEqual(0, _service.TotalWrites);
    }

    // ─────────────────────────────────────────────────────────────────────
    // CREATE: Happy path + idempotent duplicate (account.address1_city -> contact.address1_city)
    // ─────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L238_1_Create_AccountCityToContactCity_ThenRepeat_CreatesOnceAndIdempotentSecondCall()
    {
        var payload = new JsonObject
        {
            ["source_entity"] = "account",
            ["target_entity"] = "contact",
            ["source_attribute"] = "address1_city",
            ["target_attribute"] = "address1_city",
            ["publish"] = false
        };

        var first = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: null,
            name: null,
            solutionName: null,
            payload: Payload(payload),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(first.IsError == true, Text(first));
        var firstJson = Structured(first);
        Assert.AreEqual("created", firstJson.GetProperty("status").GetString());
        Assert.IsTrue(firstJson.GetProperty("created").GetBoolean());
        var createdId = firstJson.GetProperty("attributeMapId").GetGuid();
        Assert.AreNotEqual(Guid.Empty, createdId);
        Assert.AreEqual(_accountToContactEntityMapId, firstJson.GetProperty("entityMapId").GetGuid());
        Assert.AreEqual("account", firstJson.GetProperty("sourceEntity").GetString());
        Assert.AreEqual("contact", firstJson.GetProperty("targetEntity").GetString());
        Assert.AreEqual("address1_city", firstJson.GetProperty("sourceAttribute").GetString());
        Assert.AreEqual("address1_city", firstJson.GetProperty("targetAttribute").GetString());
        Assert.AreEqual(1, _service.CreatedRecords.Count);

        // Repeat exact same request: must NOT create a duplicate mapping.
        var second = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: null,
            name: null,
            solutionName: null,
            payload: Payload(payload),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(second.IsError == true, Text(second));
        var secondJson = Structured(second);
        Assert.AreEqual("already_exists", secondJson.GetProperty("status").GetString());
        Assert.IsFalse(secondJson.GetProperty("created").GetBoolean());
        Assert.AreEqual(createdId, secondJson.GetProperty("attributeMapId").GetGuid());
        Assert.AreEqual(1, _service.CreatedRecords.Count, "Second identical create must produce 0 additional Create calls.");
    }

    [TestMethod]
    public async Task L238_1_Create_ConflictingTargetAlreadyMapped_BlockedWithZeroWrites()
    {
        var result = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: null,
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["source_entity"] = "account",
                ["target_entity"] = "contact",
                ["source_attribute"] = "address1_city",
                ["target_attribute"] = "address1_country"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "target_already_mapped");
        Assert.AreEqual(0, _service.TotalWrites);
    }

    // ─────────────────────────────────────────────────────────────────────
    // CREATE: Direction, Type, Length, System column guards
    // ─────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L238_1_Create_WrongDirection_ContactToAccount_BlockedWithZeroWrites()
    {
        var result = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: null,
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["source_entity"] = "contact",
                ["target_entity"] = "account",
                ["source_attribute"] = "address1_city",
                ["target_attribute"] = "address1_city"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "wrong_direction");
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public async Task L238_1_Create_IncompatibleTypes_StringToInteger_LookupTargets_GlobalPicklist_BlockedWithZeroWrites()
    {
        // String -> Integer
        var r1 = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "address1_city",
                ["target_attribute"] = "numberofchildren"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(r1.IsError == true, Text(r1));
        StringAssert.Contains(Text(r1), "incompatible_type");

        // Lookup -> Lookup with disjoint targets (account vs systemuser)
        var r2 = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "parentaccountid",
                ["target_attribute"] = "preferredsystemuserid"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(r2.IsError == true, Text(r2));
        StringAssert.Contains(Text(r2), "incompatible_type");

        // Picklist -> Picklist with different global OptionSets
        var r3 = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "global_category",
                ["target_attribute"] = "other_global_category"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(r3.IsError == true, Text(r3));
        StringAssert.Contains(Text(r3), "incompatible_type");

        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public async Task L238_1_Create_IncompatibleLength_TargetShorterThanSource_BlockedWithZeroWrites()
    {
        // account.address1_city (MaxLength=80) -> contact.short_city (MaxLength=40)
        var result = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "address1_city",
                ["target_attribute"] = "short_city"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "incompatible_length");
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public async Task L238_1_Create_SystemAndReadOnlyColumns_BlockedWithZeroWrites()
    {
        // System column createdon
        var r1 = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "createdon",
                ["target_attribute"] = "birthdate"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(r1.IsError == true, Text(r1));
        StringAssert.Contains(Text(r1), "createdon");

        // Primary ID column
        var r2 = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "accountid",
                ["target_attribute"] = "contactid"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(r2.IsError == true, Text(r2));
        StringAssert.Contains(Text(r2), "primary ID");

        // Target column with IsValidForCreate=false
        var r3 = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "address1_city",
                ["target_attribute"] = "readonly_city"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(r3.IsError == true, Text(r3));
        StringAssert.Contains(Text(r3), "IsValidForCreate=false");

        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public async Task L238_1_Create_CompatibleLookupAndGlobalPicklist_Succeed()
    {
        var lookupResult = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "parentaccountid",
                ["target_attribute"] = "parentcustomerid",
                ["publish"] = false
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(lookupResult.IsError == true, Text(lookupResult));

        var picklistResult = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "global_category",
                ["target_attribute"] = "global_category",
                ["publish"] = false
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(picklistResult.IsError == true, Text(picklistResult));
        Assert.AreEqual(2, _service.CreatedRecords.Count);
    }

    [TestMethod]
    public async Task L238_1_Create_DryRun_PreviewsWithZeroWrites()
    {
        var result = await AttributeMapOperations.RunAsync(
            NewConn(dryRun: true),
            action: "create",
            entityName: "account",
            name: null,
            solutionName: null,
            payload: Payload(new JsonObject
            {
                ["target_entity"] = "contact",
                ["source_attribute"] = "address1_city",
                ["target_attribute"] = "address1_city"
            }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "[DryRun]");
        Assert.AreEqual("not_executed", Structured(result).GetProperty("status").GetString());
        Assert.AreEqual(0, _service.TotalWrites);
    }

    // ─────────────────────────────────────────────────────────────────────
    // DELETE: Only attributemap deleted, parent entitymap preserved, guards
    // ─────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L576_1_Delete_RemovesOnlyAttributeMap_NeverDeletesSharedParentEntityMap()
    {
        var result = await AttributeMapOperations.RunAsync(
            NewConn(dryRun: false, bypassElicitation: true),
            action: "delete",
            entityName: null,
            name: _existingCustomMapId.ToString("D"),
            solutionName: null,
            payload: Payload(new JsonObject { ["publish"] = false }),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var json = Structured(result);
        Assert.AreEqual("deleted", json.GetProperty("status").GetString());
        Assert.IsTrue(json.GetProperty("deleted").GetBoolean());
        Assert.IsTrue(json.GetProperty("parentEntityMapPreserved").GetBoolean());
        Assert.AreEqual(_existingCustomMapId, json.GetProperty("attributeMapId").GetGuid());
        Assert.AreEqual(_accountToContactEntityMapId, json.GetProperty("entityMapId").GetGuid());

        Assert.AreEqual(1, _service.DeletedCalls.Count);
        Assert.AreEqual("attributemap", _service.DeletedCalls[0].EntityName);
        Assert.AreEqual(_existingCustomMapId, _service.DeletedCalls[0].Id);
        Assert.IsFalse(_service.DeletedCalls.Any(d => string.Equals(d.EntityName, "entitymap", StringComparison.OrdinalIgnoreCase)),
            "Shared parent entitymap must NEVER be deleted.");
        Assert.IsTrue(_service.EntityMaps.ContainsKey(_accountToContactEntityMapId),
            "Parent entitymap must remain in Dataverse.");
        Assert.IsFalse(_service.AttributeMaps.ContainsKey(_existingCustomMapId));
    }

    [TestMethod]
    public async Task L576_1_Delete_ManagedAndSystemAttributeMaps_BlockedWithZeroDeletes()
    {
        var managedResult = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "delete",
            entityName: null,
            name: _existingManagedMapId.ToString("D"),
            solutionName: null,
            payload: Payload(),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(managedResult.IsError == true, Text(managedResult));
        StringAssert.Contains(Text(managedResult), "blocked_managed");

        var systemResult = await AttributeMapOperations.RunAsync(
            NewConn(),
            action: "delete",
            entityName: null,
            name: _existingSystemMapId.ToString("D"),
            solutionName: null,
            payload: Payload(),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(systemResult.IsError == true, Text(systemResult));
        StringAssert.Contains(Text(systemResult), "blocked_system");

        Assert.AreEqual(0, _service.DeletedCalls.Count);
        Assert.AreEqual(0, _service.TotalWrites);
    }

    [TestMethod]
    public async Task L576_1_Delete_DryRunAndCancelledConfirmation_ZeroDeletes()
    {
        var dryRunResult = await AttributeMapOperations.RunAsync(
            NewConn(dryRun: true),
            action: "delete",
            entityName: null,
            name: _existingCustomMapId.ToString("D"),
            solutionName: null,
            payload: Payload(),
            askUser: null,
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(dryRunResult.IsError == true, Text(dryRunResult));
        StringAssert.Contains(Text(dryRunResult), "[DryRun]");
        Assert.AreEqual("not_executed", Structured(dryRunResult).GetProperty("status").GetString());
        Assert.AreEqual(0, _service.DeletedCalls.Count);

        var cancelResult = await AttributeMapOperations.RunAsync(
            NewConn(dryRun: false, bypassElicitation: false),
            action: "delete",
            entityName: null,
            name: _existingCustomMapId.ToString("D"),
            solutionName: null,
            payload: Payload(),
            askUser: (_, _) => Task.FromResult(new ElicitResult { Action = "cancel" }),
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(cancelResult.IsError == true, Text(cancelResult));
        Assert.AreEqual(0, _service.DeletedCalls.Count);
        Assert.IsTrue(_service.AttributeMaps.ContainsKey(_existingCustomMapId));
        Assert.IsTrue(_service.EntityMaps.ContainsKey(_accountToContactEntityMapId));
    }

    // ─────────────────────────────────────────────────────────────────────
    // Metadata builders & fake IOrganizationService
    // ─────────────────────────────────────────────────────────────────────

    private static EntityMetadata BuildAccountMetadata()
    {
        var meta = new EntityMetadata { LogicalName = "account", IsCustomizable = new BooleanManagedProperty(true) };
        SetProp(meta, nameof(EntityMetadata.PrimaryIdAttribute), "accountid");

        var attrs = new AttributeMetadata[]
        {
            MakePrimaryId("accountid"),
            MakeString("address1_city", 80),
            MakeString("address1_country", 80),
            MakeString("telephone1", 50),
            MakeDateTime("createdon"),
            MakeLookup("parentaccountid", "account"),
            MakePicklist("global_category", "devkit_global_category", isGlobal: true)
        };
        SetProp(meta, nameof(EntityMetadata.Attributes), attrs);
        return meta;
    }

    private static EntityMetadata BuildContactMetadata()
    {
        var meta = new EntityMetadata { LogicalName = "contact", IsCustomizable = new BooleanManagedProperty(true) };
        SetProp(meta, nameof(EntityMetadata.PrimaryIdAttribute), "contactid");

        var readonlyCity = MakeString("readonly_city", 80);
        SetProp(readonlyCity, nameof(AttributeMetadata.IsValidForCreate), false);

        var attrs = new AttributeMetadata[]
        {
            MakePrimaryId("contactid"),
            MakeString("address1_city", 80),
            MakeString("address1_country", 80),
            MakeString("telephone1", 50),
            MakeString("short_city", 40),
            readonlyCity,
            MakeInteger("numberofchildren"),
            MakeDateTime("birthdate"),
            MakeLookup("parentcustomerid", "account", "contact"),
            MakeLookup("preferredsystemuserid", "systemuser"),
            MakePicklist("global_category", "devkit_global_category", isGlobal: true),
            MakePicklist("other_global_category", "devkit_other_category", isGlobal: true)
        };
        SetProp(meta, nameof(EntityMetadata.Attributes), attrs);
        return meta;
    }

    private static AttributeMetadata MakePrimaryId(string logicalName)
    {
        var attr = new UniqueIdentifierAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName };
        SetProp(attr, nameof(AttributeMetadata.IsPrimaryId), true);
        return attr;
    }

    private static StringAttributeMetadata MakeString(string logicalName, int maxLength)
    {
        var attr = new StringAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName, MaxLength = maxLength };
        SetProp(attr, nameof(AttributeMetadata.IsValidForCreate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForUpdate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForRead), true);
        return attr;
    }

    private static IntegerAttributeMetadata MakeInteger(string logicalName)
    {
        var attr = new IntegerAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName };
        SetProp(attr, nameof(AttributeMetadata.IsValidForCreate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForUpdate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForRead), true);
        return attr;
    }

    private static DateTimeAttributeMetadata MakeDateTime(string logicalName)
    {
        var attr = new DateTimeAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName };
        SetProp(attr, nameof(AttributeMetadata.IsValidForCreate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForUpdate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForRead), true);
        return attr;
    }

    private static LookupAttributeMetadata MakeLookup(string logicalName, params string[] targets)
    {
        var attr = new LookupAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName, Targets = targets };
        SetProp(attr, nameof(AttributeMetadata.IsValidForCreate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForUpdate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForRead), true);
        return attr;
    }

    private static PicklistAttributeMetadata MakePicklist(string logicalName, string optionSetName, bool isGlobal)
    {
        var attr = new PicklistAttributeMetadata
        {
            LogicalName = logicalName,
            SchemaName = logicalName,
            OptionSet = new OptionSetMetadata { Name = optionSetName, IsGlobal = isGlobal }
        };
        SetProp(attr, nameof(AttributeMetadata.IsValidForCreate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForUpdate), true);
        SetProp(attr, nameof(AttributeMetadata.IsValidForRead), true);
        return attr;
    }

    private static void SetProp(object target, string propertyName, object? value)
    {
        var prop = target.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.IsNotNull(prop, $"Property '{propertyName}' not found on {target.GetType().Name}.");
        prop.SetValue(target, value);
    }

    private sealed class FakeAttributeMapOrgService : IOrganizationService
    {
        public Dictionary<Guid, Entity> EntityMaps { get; } = [];
        public Dictionary<Guid, Entity> AttributeMaps { get; } = [];
        public Dictionary<string, EntityMetadata> Entities { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<Entity> CreatedRecords { get; } = [];
        public List<(string EntityName, Guid Id)> DeletedCalls { get; } = [];
        public int Publishes { get; private set; }
        public int TotalWrites => CreatedRecords.Count + DeletedCalls.Count;

        public Guid Create(Entity entity)
        {
            var id = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
            var clone = new Entity(entity.LogicalName, id);
            foreach (var kv in entity.Attributes)
                clone[kv.Key] = kv.Value;

            if (string.Equals(entity.LogicalName, "attributemap", StringComparison.OrdinalIgnoreCase))
            {
                clone["attributemapid"] = id;
                if (!clone.Contains("issystem")) clone["issystem"] = false;
                if (!clone.Contains("ismanaged")) clone["ismanaged"] = false;
                AttributeMaps[id] = clone;
            }

            CreatedRecords.Add(clone);
            return id;
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            if (string.Equals(entityName, "attributemap", StringComparison.OrdinalIgnoreCase) && AttributeMaps.TryGetValue(id, out var am))
                return am;
            if (string.Equals(entityName, "entitymap", StringComparison.OrdinalIgnoreCase) && EntityMaps.TryGetValue(id, out var em))
                return em;
            throw new FaultException($"Record '{entityName}' ({id}) not found.");
        }

        public void Update(Entity entity) => throw new NotSupportedException("AttributeMapOperations should not call Update.");

        public void Delete(string entityName, Guid id)
        {
            DeletedCalls.Add((entityName, id));
            if (string.Equals(entityName, "attributemap", StringComparison.OrdinalIgnoreCase))
                AttributeMaps.Remove(id);
            else if (string.Equals(entityName, "entitymap", StringComparison.OrdinalIgnoreCase))
                EntityMaps.Remove(id);
        }

        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();

        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is QueryExpression qe)
            {
                if (string.Equals(qe.EntityName, "entitymap", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection(EntityMaps.Values.ToList());
                if (string.Equals(qe.EntityName, "attributemap", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection(AttributeMaps.Values.ToList());
            }
            return new EntityCollection();
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            switch (request)
            {
                case RetrieveEntityRequest re:
                {
                    var resp = new RetrieveEntityResponse();
                    if (Entities.TryGetValue(re.LogicalName, out var meta))
                        resp.Results["EntityMetadata"] = meta;
                    return resp;
                }
                case PublishXmlRequest:
                    Publishes++;
                    return new OrganizationResponse();
                default:
                    return new OrganizationResponse();
            }
        }
    }
}
