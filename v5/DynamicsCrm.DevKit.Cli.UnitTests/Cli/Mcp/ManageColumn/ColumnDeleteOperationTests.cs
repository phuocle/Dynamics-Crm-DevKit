#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn;

[TestClass]
[DoNotParallelize]
public sealed class ColumnDeleteOperationTests
{
    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypassElicitation = false, string env = "dev")
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://col-delete-test.crm.dynamics.com"));
        return new ConnectionBundle(env, fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypassElicitation);
    }

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Accept(
        Action<ElicitRequestParams>? inspect = null,
        string? typedColumnName = "dev_legacycode") =>
        (req, _) =>
        {
            inspect?.Invoke(req);
            var content = new Dictionary<string, JsonElement>
            {
                ["confirmDeleteColumn"] = JsonDocument.Parse("true").RootElement
            };
            if (typedColumnName != null)
                content["confirmColumnName"] = JsonSerializer.SerializeToElement(typedColumnName);
            return Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = content
            });
        };

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Respond(string action) =>
        (_, _) => Task.FromResult(new ElicitResult { Action = action });

    private static StringAttributeMetadata CustomString(
        string logicalName = "dev_legacycode",
        string schemaName = "dev_LegacyCode",
        string displayName = "Legacy Code",
        bool? isCustom = true,
        bool? isManaged = false,
        Guid? metadataId = null,
        bool? isPrimaryId = false,
        bool? isPrimaryName = false,
        string? attributeOf = null)
    {
        var attr = new StringAttributeMetadata
        {
            LogicalName = logicalName,
            SchemaName = schemaName,
            DisplayName = new Label(displayName, 1033),
            MetadataId = metadataId ?? Guid.NewGuid()
        };
        SetProperty(attr, nameof(AttributeMetadata.IsCustomAttribute), isCustom);
        SetProperty(attr, nameof(AttributeMetadata.IsManaged), isManaged);
        SetProperty(attr, nameof(AttributeMetadata.IsPrimaryId), isPrimaryId);
        SetProperty(attr, nameof(AttributeMetadata.IsPrimaryName), isPrimaryName);
        if (attributeOf != null)
            SetProperty(attr, nameof(AttributeMetadata.AttributeOf), attributeOf);
        return attr;
    }

    private static EntityMetadata BuildEntity(
        string logicalName,
        AttributeMetadata[] attributes,
        OneToManyRelationshipMetadata[]? manyToOne = null,
        EntityKeyMetadata[]? keys = null,
        string primaryId = "accountid",
        string primaryName = "name")
    {
        var meta = TestMetadata.Entity(logicalName, "Account", attributes);
        SetProperty(meta, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
        SetProperty(meta, nameof(EntityMetadata.PrimaryNameAttribute), primaryName);
        if (manyToOne != null)
            SetProperty(meta, nameof(EntityMetadata.ManyToOneRelationships), manyToOne);
        if (keys != null)
            SetProperty(meta, nameof(EntityMetadata.Keys), keys);
        return meta;
    }

    private static void SetProperty<T>(object target, string propertyName, T value)
    {
        var prop = target.GetType().GetProperty(propertyName)
            ?? throw new InvalidOperationException($"Property '{propertyName}' not found on {target.GetType().Name}.");
        prop.SetValue(target, value);
    }

    private static Entity DependencyRow(int dependentType, string dependentTypeName, Guid? dependentObjectId = null)
    {
        var row = new Entity("dependency", Guid.NewGuid())
        {
            ["dependencytype"] = new OptionSetValue(2),
            ["dependentcomponenttype"] = new OptionSetValue(dependentType),
            ["dependentcomponentobjectid"] = dependentObjectId ?? Guid.NewGuid(),
            ["requiredcomponenttype"] = new OptionSetValue(2),
            ["requiredcomponentobjectid"] = Guid.NewGuid()
        };
        row.FormattedValues["dependentcomponenttype"] = dependentTypeName;
        return row;
    }

    private static void WireMetadataAndDependencies(
        FakeSdkClient fake,
        EntityMetadata entityMeta,
        EntityCollection? dependencies = null,
        List<OrganizationRequest>? executedMutations = null,
        bool failPublish = false)
    {
        fake.OnExecute = req =>
        {
            switch (req)
            {
                case RetrieveAllEntitiesRequest:
                    return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } };
                case RetrieveEntityRequest read when read.LogicalName != entityMeta.LogicalName:
                    return TestMetadata.PublishedTable(read);
                case RetrieveEntityRequest:
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } };
                case RetrieveDependenciesForDeleteRequest:
                    return new RetrieveDependenciesForDeleteResponse
                    {
                        Results = { ["EntityCollection"] = dependencies ?? new EntityCollection() }
                    };
                case DeleteAttributeRequest:
                    executedMutations?.Add(req);
                    return new DeleteAttributeResponse();
                case PublishXmlRequest:
                    executedMutations?.Add(req);
                    if (failPublish)
                        throw new InvalidOperationException("Simulated publish failure.");
                    return new PublishXmlResponse();
                default:
                    throw new InvalidOperationException($"Unexpected request: {req.RequestName}");
            }
        };
    }

    [TestMethod]
    public async Task Delete_MissingEntityOrColumnName_ReturnsError()
    {
        using var fake = new FakeSdkClient();
        var conn = MakeBundle(fake);

        var missingEntity = await ColumnDeleteOperation.RunAsync(conn, "", "dev_legacycode", McpPayload.From(null), Accept(), CancellationToken.None);
        Assert.IsTrue(missingEntity.IsError == true);
        StringAssert.Contains(Text(missingEntity), "entity_name is required");

        var missingName = await ColumnDeleteOperation.RunAsync(conn, "account", "", McpPayload.From(null), Accept(), CancellationToken.None);
        Assert.IsTrue(missingName.IsError == true);
        StringAssert.Contains(Text(missingName), "name is required for column delete.");
        Assert.IsFalse(Text(missingName).Contains("payload.logical_name"));
    }

    [TestMethod]
    public async Task Delete_ColumnNotFound_AndFuzzyNameDoesNotMatch_ReturnsError()
    {
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode", "dev_LegacyCode", "Legacy Code");
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]));

        var conn = MakeBundle(fake);

        // Partial/display name must NOT match for permanent deletion
        var byDisplay = await ColumnDeleteOperation.RunAsync(conn, "account", "Legacy Code", McpPayload.From(null), Accept(), CancellationToken.None);
        Assert.IsTrue(byDisplay.IsError == true);
        StringAssert.Contains(Text(byDisplay), "was not found");

        var byPartial = await ColumnDeleteOperation.RunAsync(conn, "account", "legacy", McpPayload.From(null), Accept(), CancellationToken.None);
        Assert.IsTrue(byPartial.IsError == true);
        StringAssert.Contains(Text(byPartial), "was not found");
    }

    [TestMethod]
    public async Task Delete_ProtectedColumns_VirtualPrimarySystemManagedUnknown_AreBlocked()
    {
        using var fake = new FakeSdkClient();
        var virtualAttr = CustomString("dev_amount_base", "dev_Amount_Base", "Amount (Base)", attributeOf: "dev_amount");
        var primaryId = CustomString("accountid", "AccountId", "Account", isPrimaryId: true);
        var primaryName = CustomString("dev_name", "dev_Name", "Name", isPrimaryName: true);
        var systemAttr = CustomString("description", "Description", "Description", isCustom: false);
        var unknownCustom = CustomString("dev_unknowncustom", "dev_UnknownCustom", "Unknown Custom", isCustom: null);
        var managedAttr = CustomString("msdyn_field", "msdyn_Field", "Managed Field", isManaged: true);
        var unknownManaged = CustomString("dev_unknownmanaged", "dev_UnknownManaged", "Unknown Managed", isManaged: null);
        var noMetadataId = CustomString("dev_noid", "dev_NoId", "No MetadataId");
        noMetadataId.MetadataId = null;

        var entityMeta = BuildEntity("account",
            [virtualAttr, primaryId, primaryName, systemAttr, unknownCustom, managedAttr, unknownManaged, noMetadataId],
            primaryId: "accountid",
            primaryName: "dev_name");

        var mutations = new List<OrganizationRequest>();
        WireMetadataAndDependencies(fake, entityMeta, executedMutations: mutations);
        var conn = MakeBundle(fake);

        var cases = new (string Name, string ExpectedStatus)[]
        {
            ("dev_amount_base", "blocked_virtual_attribute"),
            ("accountid", "blocked_primary_column"),
            ("dev_name", "blocked_primary_column"),
            ("description", "blocked_system_column"),
            ("dev_unknowncustom", "custom_status_unknown"),
            ("msdyn_field", "blocked_managed"),
            ("dev_unknownmanaged", "managed_status_unknown"),
            ("dev_noid", "metadata_id_missing")
        };

        foreach (var (colName, expectedStatus) in cases)
        {
            var result = await ColumnDeleteOperation.RunAsync(conn, "account", colName, McpPayload.From(null), Accept(), CancellationToken.None);
            Assert.IsTrue(result.IsError == true, $"Expected error for {colName}, got: {Text(result)}");
            Assert.AreEqual(expectedStatus, result.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString(), $"Status mismatch for {colName}");
        }

        Assert.AreEqual(0, mutations.Count);
    }

    [TestMethod]
    public async Task Delete_LookupAndCustomerColumn_IgnoresSelfLinks_ConfirmsAndPublishesAffectedTables()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        using var fake = new FakeSdkClient();
        var attrId = Guid.NewGuid();
        var relAccountId = Guid.NewGuid();
        var relContactId = Guid.NewGuid();

        var customerAttr = new LookupAttributeMetadata
        {
            LogicalName = "dev_customerid",
            SchemaName = "dev_CustomerId",
            DisplayName = new Label("Customer", 1033),
            MetadataId = attrId
        };
        SetProperty(customerAttr, nameof(AttributeMetadata.AttributeType), (AttributeTypeCode?)AttributeTypeCode.Customer);
        SetProperty(customerAttr, nameof(AttributeMetadata.AttributeTypeName), AttributeTypeDisplayName.CustomerType);
        SetProperty(customerAttr, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProperty(customerAttr, nameof(AttributeMetadata.IsManaged), (bool?)false);

        var relAccount = new OneToManyRelationshipMetadata
        {
            MetadataId = relAccountId,
            SchemaName = "dev_ticket_account_customer",
            ReferencingAttribute = "dev_customerid",
            ReferencingEntity = "dev_ticket",
            ReferencedEntity = "account"
        };
        SetProperty(relAccount, nameof(RelationshipMetadataBase.IsManaged), (bool?)false);

        var relContact = new OneToManyRelationshipMetadata
        {
            MetadataId = relContactId,
            SchemaName = "dev_ticket_contact_customer",
            ReferencingAttribute = "dev_customerid",
            ReferencingEntity = "dev_ticket",
            ReferencedEntity = "contact"
        };
        SetProperty(relContact, nameof(RelationshipMetadataBase.IsManaged), (bool?)false);

        var entityMeta = BuildEntity("dev_ticket", [customerAttr], manyToOne: [relAccount, relContact], primaryId: "dev_ticketid", primaryName: "dev_name");
        var mutations = new List<OrganizationRequest>();
        var depCalls = new List<(int ComponentType, Guid ObjectId)>();

        fake.OnExecute = req =>
        {
            switch (req)
            {
                case RetrieveAllEntitiesRequest:
                    return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } };
                case RetrieveEntityRequest read when read.LogicalName != entityMeta.LogicalName:
                    return TestMetadata.PublishedTable(read);
                case RetrieveEntityRequest:
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } };
                case RetrieveDependenciesForDeleteRequest depReq:
                    depCalls.Add((depReq.ComponentType, depReq.ObjectId));
                    if (depReq.ComponentType == 2 && depReq.ObjectId == attrId)
                    {
                        // Self-owned backing 1:N relationships returned by Dataverse must NOT block deletion.
                        return new RetrieveDependenciesForDeleteResponse
                        {
                            Results =
                            {
                                ["EntityCollection"] = new EntityCollection([
                                    DependencyRow(10, "Relationship", relAccountId),
                                    DependencyRow(10, "Relationship", relContactId)
                                ])
                            }
                        };
                    }
                    // Self-reference from backing relationship back to the lookup attribute must NOT block.
                    return new RetrieveDependenciesForDeleteResponse
                    {
                        Results =
                        {
                            ["EntityCollection"] = new EntityCollection([DependencyRow(2, "Attribute", attrId)])
                        }
                    };
                case DeleteAttributeRequest:
                    mutations.Add(req);
                    return new DeleteAttributeResponse();
                case PublishXmlRequest:
                    mutations.Add(req);
                    return new PublishXmlResponse();
                default:
                    throw new InvalidOperationException(req.RequestName);
            }
        };

        ElicitRequestParams? capturedPrompt = null;
        var result = await ColumnDeleteOperation.RunAsync(
            MakeBundle(fake),
            "dev_ticket",
            "dev_customerid",
            McpPayload.From(null),
            Accept(p => capturedPrompt = p, typedColumnName: "dev_customerid"),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("deleted", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsTrue(result.StructuredContent!.Value.GetProperty("published").GetBoolean());

        // Checked column (type 2) + both backing 1:N relationships (type 10)
        Assert.IsTrue(depCalls.Contains((2, attrId)));
        Assert.IsTrue(depCalls.Contains((10, relAccountId)));
        Assert.IsTrue(depCalls.Contains((10, relContactId)));

        // Elicitation prompt summarizes the associated 1:N relationships count
        Assert.IsNotNull(capturedPrompt);
        StringAssert.Contains(capturedPrompt.Message, "2 related 1:N link(s)");

        var delReq = mutations.OfType<DeleteAttributeRequest>().Single();
        Assert.AreEqual("dev_ticket", delReq.EntityLogicalName);
        Assert.AreEqual("dev_customerid", delReq.LogicalName);

        var pubReq = mutations.OfType<PublishXmlRequest>().Single();
        StringAssert.Contains(pubReq.ParameterXml, "<entity>dev_ticket</entity>");
        StringAssert.Contains(pubReq.ParameterXml, "<entity>account</entity>");
        StringAssert.Contains(pubReq.ParameterXml, "<entity>contact</entity>");
    }

    [TestMethod]
    public async Task Delete_LookupColumn_WithExternalRelationshipDependencyOrManagedRelationship_BlocksWithoutDelete()
    {
        using var fake = new FakeSdkClient();
        var attrId = Guid.NewGuid();
        var relId = Guid.NewGuid();

        var lookupAttr = new LookupAttributeMetadata
        {
            LogicalName = "dev_parentticketid",
            SchemaName = "dev_ParentTicketId",
            DisplayName = new Label("Parent Ticket", 1033),
            MetadataId = attrId
        };
        SetProperty(lookupAttr, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProperty(lookupAttr, nameof(AttributeMetadata.IsManaged), (bool?)false);

        // Case 1: Backing 1:N relationship has an external System Form (subgrid) dependency
        var relWithSubgrid = new OneToManyRelationshipMetadata
        {
            MetadataId = relId,
            SchemaName = "dev_account_dev_parentticketid",
            ReferencingAttribute = "dev_parentticketid",
            ReferencingEntity = "account",
            ReferencedEntity = "account"
        };
        SetProperty(relWithSubgrid, nameof(RelationshipMetadataBase.IsManaged), (bool?)false);

        var entityMeta = BuildEntity("account", [lookupAttr], manyToOne: [relWithSubgrid]);
        var mutations = new List<OrganizationRequest>();
        var elicitationCalled = false;

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            RetrieveDependenciesForDeleteRequest depReq when depReq.ComponentType == 10 && depReq.ObjectId == relId =>
                new RetrieveDependenciesForDeleteResponse
                {
                    Results = { ["EntityCollection"] = new EntityCollection([DependencyRow(60, "System Form")]) }
                },
            RetrieveDependenciesForDeleteRequest =>
                new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            DeleteAttributeRequest => throw new AssertFailedException("DeleteAttributeRequest must not execute when relationship dependency exists."),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var depBlocked = await ColumnDeleteOperation.RunAsync(
            MakeBundle(fake),
            "account",
            "dev_parentticketid",
            McpPayload.From(null),
            Accept(_ => elicitationCalled = true),
            CancellationToken.None);
        Assert.IsTrue(depBlocked.IsError == true, Text(depBlocked));
        Assert.IsFalse(elicitationCalled);
        Assert.AreEqual("blocked_dependencies", depBlocked.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        StringAssert.Contains(Text(depBlocked), "System Form: 1");

        // Case 2: Backing 1:N relationship is managed
        var managedRel = new OneToManyRelationshipMetadata
        {
            MetadataId = relId,
            SchemaName = "msdyn_account_dev_parentticketid",
            ReferencingAttribute = "dev_parentticketid",
            ReferencingEntity = "account",
            ReferencedEntity = "account"
        };
        SetProperty(managedRel, nameof(RelationshipMetadataBase.IsManaged), (bool?)true);
        WireMetadataAndDependencies(fake, BuildEntity("account", [lookupAttr], manyToOne: [managedRel]), executedMutations: mutations);

        var managedBlocked = await ColumnDeleteOperation.RunAsync(MakeBundle(fake), "account", "dev_parentticketid", McpPayload.From(null), Accept(), CancellationToken.None);
        Assert.IsTrue(managedBlocked.IsError == true);
        Assert.AreEqual("blocked_managed", managedBlocked.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());

        // Case 3: Backing relationship missing MetadataId -> fail-closed
        var noIdRel = new OneToManyRelationshipMetadata
        {
            MetadataId = null,
            SchemaName = "dev_account_noid_rel",
            ReferencingAttribute = "dev_parentticketid",
            ReferencingEntity = "account",
            ReferencedEntity = "account"
        };
        SetProperty(noIdRel, nameof(RelationshipMetadataBase.IsManaged), (bool?)false);
        WireMetadataAndDependencies(fake, BuildEntity("account", [lookupAttr], manyToOne: [noIdRel]), executedMutations: mutations);

        var noIdBlocked = await ColumnDeleteOperation.RunAsync(MakeBundle(fake), "account", "dev_parentticketid", McpPayload.From(null), Accept(), CancellationToken.None);
        Assert.IsTrue(noIdBlocked.IsError == true);
        Assert.AreEqual("relationship_metadata_id_missing", noIdBlocked.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual(0, mutations.Count);
    }

    [TestMethod]
    public async Task Delete_WhenSdkDependenciesExist_BlocksWithoutElicitationOrDelete()
    {
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode");
        var deps = new EntityCollection([
            DependencyRow(60, "System Form"),
            DependencyRow(26, "Saved Query")
        ]);
        var mutations = new List<OrganizationRequest>();
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), deps, mutations);

        var elicitationCalled = false;
        var result = await ColumnDeleteOperation.RunAsync(
            MakeBundle(fake),
            "account",
            "dev_legacycode",
            McpPayload.From(null),
            Accept(_ => elicitationCalled = true),
            CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        Assert.IsFalse(elicitationCalled, "Elicitation must NOT be invoked when dependencies exist.");
        Assert.AreEqual(0, mutations.Count, "No delete or publish may execute when dependencies exist.");

        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("blocked_dependencies", details.GetProperty("status").GetString());
        Assert.AreEqual(2, details.GetProperty("dependencyCheck").GetProperty("count").GetInt32());
        StringAssert.Contains(Text(result), "System Form: 1");
        StringAssert.Contains(Text(result), "Saved Query: 1");
        StringAssert.Contains(Text(result), "manage_admin(resource='publish')");
    }

    [TestMethod]
    public async Task Delete_WhenDependencyResultTruncatedOrAlternateKeyReferencesColumn_BlocksWithoutDelete()
    {
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode");
        var mutations = new List<OrganizationRequest>();

        // Case 1: MoreRecords=true even with 0 entities returned
        var truncatedDeps = new EntityCollection { MoreRecords = true };
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), truncatedDeps, mutations);
        var truncatedResult = await ColumnDeleteOperation.RunAsync(MakeBundle(fake), "account", "dev_legacycode", McpPayload.From(null), Accept(), CancellationToken.None);
        Assert.IsTrue(truncatedResult.IsError == true);
        Assert.AreEqual("blocked_dependencies", truncatedResult.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.IsTrue(truncatedResult.StructuredContent!.Value.GetProperty("details").GetProperty("dependencyCheck").GetProperty("hasMore").GetBoolean());

        // Case 2: Alternate key on entity references this column
        var key = new EntityKeyMetadata { LogicalName = "dev_legacy_key", KeyAttributes = ["dev_legacycode"] };
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr], keys: [key]), new EntityCollection(), mutations);
        var keyResult = await ColumnDeleteOperation.RunAsync(MakeBundle(fake), "account", "dev_legacycode", McpPayload.From(null), Accept(), CancellationToken.None);
        Assert.IsTrue(keyResult.IsError == true);
        Assert.AreEqual("blocked_dependencies", keyResult.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        StringAssert.Contains(Text(keyResult), "dev_legacy_key");
        Assert.AreEqual(0, mutations.Count);
    }

    [TestMethod]
    public async Task Delete_DryRun_ChecksDependenciesAndPreviewsWithoutMutationOrElicitation()
    {
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode", displayName: "Legacy Code");
        var mutations = new List<OrganizationRequest>();

        // DryRun still fails when dependencies exist
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), new EntityCollection([DependencyRow(60, "System Form")]), mutations);
        var dryBlocked = await ColumnDeleteOperation.RunAsync(MakeBundle(fake, dryRun: true), "account", "dev_legacycode", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(dryBlocked.IsError == true);
        Assert.AreEqual("blocked_dependencies", dryBlocked.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());

        // DryRun succeeds with preview when 0 dependencies
        var elicitationCalled = false;
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), new EntityCollection(), mutations);
        var dryOk = await ColumnDeleteOperation.RunAsync(
            MakeBundle(fake, dryRun: true),
            "account",
            "dev_legacycode",
            McpPayload.From(null),
            Accept(_ => elicitationCalled = true),
            CancellationToken.None);

        Assert.IsFalse(dryOk.IsError == true, Text(dryOk));
        StringAssert.StartsWith(Text(dryOk), "[DryRun] ");
        Assert.AreEqual("not_executed", dryOk.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(elicitationCalled);
        Assert.AreEqual(0, mutations.Count);
    }

    [TestMethod]
    public async Task Delete_ElicitationUnavailableDeclinedCancelled_ReturnsBlockedAndDoesNotDelete()
    {
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode");
        var mutations = new List<OrganizationRequest>();
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), new EntityCollection(), mutations);
        var conn = MakeBundle(fake);

        var unavailable = await ColumnDeleteOperation.RunAsync(conn, "account", "dev_legacycode", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(unavailable.IsError == true, Text(unavailable));
        StringAssert.StartsWith(Text(unavailable), "[Blocked] ");
        Assert.AreEqual("confirmation_unavailable", unavailable.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(unavailable.StructuredContent!.Value.GetProperty("executed").GetBoolean());

        var declined = await ColumnDeleteOperation.RunAsync(conn, "account", "dev_legacycode", McpPayload.From(null), Respond("decline"), CancellationToken.None);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        StringAssert.StartsWith(Text(declined), "[Blocked] ");
        Assert.AreEqual("confirmation_declined", declined.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(declined.StructuredContent!.Value.GetProperty("executed").GetBoolean());

        var submittedNo = await ColumnDeleteOperation.RunAsync(conn, "account", "dev_legacycode", McpPayload.From(null),
            (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmDeleteColumn"] = JsonSerializer.SerializeToElement(false)
                }
            }),
            CancellationToken.None);
        Assert.AreEqual("confirmation_declined", submittedNo.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(submittedNo.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.AreEqual("accept", submittedNo.StructuredContent!.Value.GetProperty("elicitation").GetProperty("rawOutcome").GetString());

        var cancelled = await ColumnDeleteOperation.RunAsync(conn, "account", "dev_legacycode", McpPayload.From(null), Respond("cancel"), CancellationToken.None);
        Assert.IsFalse(cancelled.IsError == true, Text(cancelled));
        Assert.AreEqual("confirmation_declined", cancelled.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, mutations.Count);
    }

    [TestMethod]
    public async Task Delete_ElicitationAccepted_DeletesInvalidatesCacheAndPublishes()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode", "dev_LegacyCode", "Legacy Code");
        var entityMeta = BuildEntity("account", [attr]);
        var mutations = new List<OrganizationRequest>();
        var retrieveEntityCalls = 0;

        fake.OnExecute = req =>
        {
            switch (req)
            {
                case RetrieveAllEntitiesRequest:
                    return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } };
                case RetrieveEntityRequest read when read.LogicalName != entityMeta.LogicalName:
                    return TestMetadata.PublishedTable(read);
                case RetrieveEntityRequest:
                    retrieveEntityCalls++;
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } };
                case RetrieveDependenciesForDeleteRequest:
                    return new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                case DeleteAttributeRequest:
                    mutations.Add(req);
                    return new DeleteAttributeResponse();
                case PublishXmlRequest:
                    mutations.Add(req);
                    return new PublishXmlResponse();
                default:
                    throw new InvalidOperationException(req.RequestName);
            }
        };

        // Prime EntityParserHelper attribute cache so we can verify invalidation after delete.
        _ = EntityParserHelper.ParseFieldsToEntity(fake.Client, "account", """{"dev_legacycode":"old"}""");
        var callsBeforeDelete = retrieveEntityCalls;

        ElicitRequestParams? capturedPrompt = null;
        // Pass exact SchemaName (mixed case) to verify case-insensitive SchemaName match works.
        var result = await ColumnDeleteOperation.RunAsync(
            MakeBundle(fake, env: "uat"),
            "account",
            "dev_LegacyCode",
            McpPayload.From(null),
            Accept(req => capturedPrompt = req),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Success] ");
        Assert.AreEqual("deleted", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsTrue(result.StructuredContent!.Value.GetProperty("published").GetBoolean());

        Assert.IsNotNull(capturedPrompt);
        StringAssert.Contains(capturedPrompt.Message, "account.dev_legacycode");
        StringAssert.Contains(capturedPrompt.Message, "uat");
        StringAssert.Contains(capturedPrompt.Message, "permanently lost");
        Assert.IsTrue(capturedPrompt.RequestedSchema!.Properties.ContainsKey("confirmDeleteColumn"));

        var delReq = mutations.OfType<DeleteAttributeRequest>().Single();
        Assert.AreEqual("account", delReq.EntityLogicalName);
        Assert.AreEqual("dev_legacycode", delReq.LogicalName);
        var pubReq = mutations.OfType<PublishXmlRequest>().Single();
        StringAssert.Contains(pubReq.ParameterXml, "<entity>account</entity>");

        // Subsequent ParseFieldsJson must re-fetch metadata because cache was invalidated.
        var callsAfterDelete = retrieveEntityCalls;
        _ = EntityParserHelper.ParseFieldsToEntity(fake.Client, "account", """{"dev_legacycode":"new"}""");
        Assert.IsTrue(retrieveEntityCalls > callsAfterDelete, $"Expected cache invalidation to trigger fresh RetrieveEntityRequest (before={callsBeforeDelete}, afterDelete={callsAfterDelete}, final={retrieveEntityCalls}).");
    }

    [TestMethod]
    public async Task Delete_BypassElicitationPolicy_DeletesWhenFormUnsupported()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode");
        var mutations = new List<OrganizationRequest>();
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), new EntityCollection(), mutations);

        var result = await ColumnDeleteOperation.RunAsync(
            MakeBundle(fake, bypassElicitation: true),
            "account",
            "dev_legacycode",
            McpPayload.From(null),
            askUser: null,
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("deleted", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(1, mutations.OfType<DeleteAttributeRequest>().Count());
        Assert.AreEqual(1, mutations.OfType<PublishXmlRequest>().Count());
    }

    [TestMethod]
    public async Task Delete_PublishFails_ReturnsPartialWithDeletedPublishFailedStatus()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode");
        var mutations = new List<OrganizationRequest>();
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), new EntityCollection(), mutations, failPublish: true);

        var result = await ColumnDeleteOperation.RunAsync(
            MakeBundle(fake),
            "account",
            "dev_legacycode",
            McpPayload.From(null),
            Accept(),
            CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Partial] ");
        Assert.AreEqual("deleted_publish_failed", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(result.StructuredContent!.Value.GetProperty("published").GetBoolean());
        Assert.AreEqual(1, mutations.OfType<DeleteAttributeRequest>().Count());
    }

    [TestMethod]
    public async Task ManageSchemaRouter_RoutesColumnDelete_ValidatesPayload_AndListsDeleteInInvalidActionHint()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode");
        var mutations = new List<OrganizationRequest>();
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), new EntityCollection(), mutations);

        var router = new ManageSchemaTool(new SingleResolver(MakeBundle(fake, dryRun: true)));

        // Unrelated column create/update key is rejected on delete
        var badKey = await router.InvokeAsync(
            resource: "column",
            action: "delete",
            entity_name: "account",
            name: "dev_legacycode",
            payload: new JsonObject { ["attribute_type"] = "string" });
        Assert.IsTrue(badKey.IsError == true);
        StringAssert.Contains(Text(badKey), "attribute_type");

        // Invalid action hint lists 'delete'
        var badAction = await router.InvokeAsync(
            resource: "column",
            action: "drop",
            entity_name: "account",
            name: "dev_legacycode");
        Assert.IsTrue(badAction.IsError == true);
        StringAssert.Contains(Text(badAction), "'delete'");

        // Delete accepts the resource selectors separately and rejects extra payload keys.
        var dryViaPayload = await router.InvokeAsync(
            resource: "column",
            action: "delete",
            entity_name: "account",
            payload: new JsonObject { ["logical_name"] = "dev_legacycode" });
        Assert.IsTrue(dryViaPayload.IsError == true);
        StringAssert.Contains(Text(dryViaPayload), "logical_name");
    }

    [TestMethod]
    public async Task Delete_ProgressNotifications_EmitsOnlyAfterConfirmation_MonotonicTo100_AndZeroOnBlockedDryRunOrDecline()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        using var fake = new FakeSdkClient();
        var attr = CustomString("dev_legacycode");
        var mutations = new List<OrganizationRequest>();

        static McpProgressReporter CreateReporter(List<ProgressNotificationParams> sink, string token) =>
            new((payload, _) => { sink.Add(payload); return Task.CompletedTask; }, new ProgressToken(token), minIntervalMs: 0);

        // 1. Dependency-blocked -> 0 progress notifications
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), new EntityCollection([DependencyRow(60, "System Form")]), mutations);
        var depSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(depSent, "tok-dep")))
        {
            var depBlocked = await ColumnDeleteOperation.RunAsync(MakeBundle(fake), "account", "dev_legacycode", McpPayload.From(null), Accept(), CancellationToken.None);
            Assert.IsTrue(depBlocked.IsError == true);
        }
        Assert.AreEqual(0, depSent.Count);

        // 2. DryRun -> 0 progress notifications
        WireMetadataAndDependencies(fake, BuildEntity("account", [attr]), new EntityCollection(), mutations);
        var drySent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(drySent, "tok-dry")))
        {
            var dryRes = await ColumnDeleteOperation.RunAsync(MakeBundle(fake, dryRun: true), "account", "dev_legacycode", McpPayload.From(null), Accept(), CancellationToken.None);
            Assert.IsFalse(dryRes.IsError == true);
        }
        Assert.AreEqual(0, drySent.Count);

        // 3. Elicitation declined -> 0 progress notifications
        var decSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(decSent, "tok-dec")))
        {
            var decRes = await ColumnDeleteOperation.RunAsync(MakeBundle(fake), "account", "dev_legacycode", McpPayload.From(null), Respond("decline"), CancellationToken.None);
            Assert.IsFalse(decRes.IsError == true);
        }
        Assert.AreEqual(0, decSent.Count);

        // 4. Elicitation accepted -> monotonic progress notifications on 0..100 scale ending at 100
        var liveSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(liveSent, "tok-live")))
        {
            var liveRes = await ColumnDeleteOperation.RunAsync(MakeBundle(fake), "account", "dev_legacycode", McpPayload.From(null), Accept(), CancellationToken.None);
            Assert.IsFalse(liveRes.IsError == true, Text(liveRes));
        }

        Assert.IsTrue(liveSent.Count >= 3, $"Expected >=3 progress notifications, got {liveSent.Count}.");
        Assert.IsTrue(liveSent.All(p => p.Progress.Total == 100f));
        Assert.AreEqual(10f, liveSent[0].Progress.Progress);
        StringAssert.Contains(liveSent[0].Progress.Message, "Deleting column 'account.dev_legacycode'");
        Assert.IsTrue(liveSent.Any(p => p.Progress.Progress == 40f && (p.Progress.Message?.Contains("Deleted column 'account.dev_legacycode'") == true)));
        Assert.AreEqual(100f, liveSent[^1].Progress.Progress);
        for (var i = 1; i < liveSent.Count; i++)
            Assert.IsTrue(liveSent[i].Progress.Progress >= liveSent[i - 1].Progress.Progress, "Progress must be monotonic.");
    }

    private sealed class SingleResolver(ConnectionBundle bundle) : IMcpConnectionResolver
    {
        public string StartupEnvId => bundle.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken = default) => Task.FromResult(bundle);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
