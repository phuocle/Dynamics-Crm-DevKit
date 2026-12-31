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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageTable;

[TestClass]
[DoNotParallelize]
public sealed class TableDeleteOperationTests
{
    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypassElicitation = false, string env = "dev")
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://tbl-delete-test.crm.dynamics.com"));
        return new ConnectionBundle(env, fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypassElicitation);
    }

    private static McpProgressReporter CreateReporter(List<ProgressNotificationParams> sink, string token) =>
        new((payload, _) => { sink.Add(payload); return Task.CompletedTask; }, new ProgressToken(token), minIntervalMs: 0);

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Accept(string typedTableName, Action<ElicitRequestParams>? inspect = null) =>
        (req, _) =>
        {
            inspect?.Invoke(req);
            return Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmDeleteTable"] = JsonDocument.Parse("true").RootElement,
                    ["confirmTableName"] = JsonSerializer.SerializeToElement(typedTableName)
                }
            });
        };

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Respond(string action) =>
        (_, _) => Task.FromResult(new ElicitResult { Action = action });

    private static void SetProperty<T>(object target, string propertyName, T value)
    {
        var prop = target.GetType().GetProperty(propertyName)
            ?? throw new InvalidOperationException($"Property '{propertyName}' not found on {target.GetType().Name}.");
        prop.SetValue(target, value);
    }

    private static EntityMetadata CustomTable(
        string logicalName = "dev_legacyticket",
        string schemaName = "dev_LegacyTicket",
        string displayName = "Legacy Ticket",
        bool? isCustom = true,
        bool? isManaged = false,
        bool? isIntersect = false,
        Guid? metadataId = null,
        ManyToManyRelationshipMetadata[]? manyToMany = null,
        AttributeMetadata[]? attributes = null)
    {
        var meta = TestMetadata.Entity(logicalName, displayName, attributes ?? [TestMetadata.String("dev_name", "Name")]);
        meta.SchemaName = schemaName;
        meta.MetadataId = metadataId ?? Guid.NewGuid();
        SetProperty(meta, nameof(EntityMetadata.IsCustomEntity), isCustom);
        SetProperty(meta, nameof(EntityMetadata.IsManaged), isManaged);
        SetProperty(meta, nameof(EntityMetadata.IsIntersect), isIntersect);
        if (manyToMany != null)
            SetProperty(meta, nameof(EntityMetadata.ManyToManyRelationships), manyToMany);
        return meta;
    }

    private static Entity DependencyRow(int dependentType, string dependentTypeName)
    {
        var row = new Entity("dependency", Guid.NewGuid())
        {
            ["dependencytype"] = new OptionSetValue(2),
            ["dependentcomponenttype"] = new OptionSetValue(dependentType),
            ["dependentcomponentobjectid"] = Guid.NewGuid(),
            ["requiredcomponenttype"] = new OptionSetValue(1),
            ["requiredcomponentobjectid"] = Guid.NewGuid()
        };
        row.FormattedValues["dependentcomponenttype"] = dependentTypeName;
        return row;
    }

    [TestMethod]
    public async Task Delete_MissingOrInvalidTableName_ReturnsError()
    {
        using var fake = new FakeSdkClient();
        var conn = MakeBundle(fake);

        var missing = await TableDeleteOperation.RunAsync(conn, null, null, McpPayload.From(null), Accept("dev_legacyticket"), CancellationToken.None);
        Assert.IsTrue(missing.IsError == true);
        StringAssert.Contains(Text(missing), "is required for table delete");

        // Display name with space must be rejected (no fuzzy match)
        var displayName = await TableDeleteOperation.RunAsync(conn, null, "Legacy Ticket", McpPayload.From(null), Accept("dev_legacyticket"), CancellationToken.None);
        Assert.IsTrue(displayName.IsError == true);
        StringAssert.Contains(Text(displayName), "Invalid table logical name");
    }

    [TestMethod]
    public async Task Delete_TableNotFound_ReturnsError()
    {
        using var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => throw new InvalidOperationException("Could not find an entity with name 'dev_missing'."),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var notFound = await TableDeleteOperation.RunAsync(MakeBundle(fake), null, "dev_missing", McpPayload.From(null), Accept("dev_missing"), CancellationToken.None);
        Assert.IsTrue(notFound.IsError == true);
        StringAssert.Contains(Text(notFound), "was not found");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(null)]
    public async Task Delete_ManagedTable_FastFailsImmediatelyWithoutDependencyCheckOrRecordCountOrElicitation(bool? isCustom)
    {
        using var fake = new FakeSdkClient();
        var managedTable = CustomTable("msdyn_manageditem", "msdyn_ManagedItem", "Managed Item", isCustom: isCustom, isManaged: true);
        var dependencyChecked = false;
        var recordCountChecked = false;
        var deleteCalled = false;
        var elicitationCalled = false;

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = managedTable } },
            RetrieveDependenciesForDeleteRequest => Mark(ref dependencyChecked, new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } }),
            RetrieveTotalRecordCountRequest => Mark(ref recordCountChecked, new RetrieveTotalRecordCountResponse()),
            DeleteEntityRequest => Mark(ref deleteCalled, new DeleteEntityResponse()),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var progress = new List<ProgressNotificationParams>();
        CallToolResult result;
        using (McpProgressContext.Begin(CreateReporter(progress, "tok-managed")))
        {
            result = await TableDeleteOperation.RunAsync(
                MakeBundle(fake),
                null,
                "msdyn_manageditem",
                McpPayload.From(null),
                Accept("msdyn_manageditem", _ => elicitationCalled = true),
                CancellationToken.None);
        }

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "Managed table 'msdyn_manageditem' cannot be deleted");
        Assert.AreEqual("blocked_managed", result.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.IsFalse(dependencyChecked, "Managed table must fast-fail BEFORE dependency check.");
        Assert.IsFalse(recordCountChecked, "Managed table must fast-fail BEFORE record count.");
        Assert.IsFalse(elicitationCalled, "Managed table must fast-fail BEFORE elicitation.");
        Assert.IsFalse(deleteCalled, "Managed table must never execute DeleteEntityRequest.");
        Assert.AreEqual(0, progress.Count, "Managed table must emit 0 progress notifications.");
    }

    [TestMethod]
    public async Task Delete_SystemUnknownIntersectAndMissingMetadataId_FastFailBeforeDependencies()
    {
        using var fake = new FakeSdkClient();
        var nnRel = new ManyToManyRelationshipMetadata
        {
            SchemaName = "dev_account_contact_nn",
            IntersectEntityName = "dev_account_contact"
        };
        var tables = new Dictionary<string, EntityMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["account"] = CustomTable("account", "Account", "Account", isCustom: false, isManaged: true),
            ["dev_unknowncustom"] = CustomTable("dev_unknowncustom", "dev_UnknownCustom", "Unknown Custom", isCustom: null, isManaged: false),
            ["dev_unknownmanaged"] = CustomTable("dev_unknownmanaged", "dev_UnknownManaged", "Unknown Managed", isCustom: true, isManaged: null),
            ["dev_account_contact"] = CustomTable("dev_account_contact", "dev_account_contact", "Account Contact", isCustom: true, isManaged: false, isIntersect: true, manyToMany: [nnRel]),
            ["dev_noid"] = CustomTable("dev_noid", "dev_NoId", "No MetadataId", isCustom: true, isManaged: false)
        };
        tables["dev_noid"].MetadataId = null;

        var dependencyChecked = false;
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest re => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = tables[re.LogicalName] } },
            RetrieveDependenciesForDeleteRequest => Mark(ref dependencyChecked, new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } }),
            DeleteEntityRequest => throw new AssertFailedException("DeleteEntityRequest must not execute for blocked tables."),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var conn = MakeBundle(fake);
        var cases = new (string Table, string ExpectedStatus)[]
        {
            ("account", "blocked_system_table"),
            ("dev_unknowncustom", "custom_status_unknown"),
            ("dev_unknownmanaged", "managed_status_unknown"),
            ("dev_account_contact", "blocked_intersect_table"),
            ("dev_noid", "metadata_id_missing")
        };

        foreach (var (table, expectedStatus) in cases)
        {
            var res = await TableDeleteOperation.RunAsync(conn, null, table, McpPayload.From(null), Accept(table), CancellationToken.None);
            Assert.IsTrue(res.IsError == true, $"Expected error for {table}, got: {Text(res)}");
            Assert.AreEqual(expectedStatus, res.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString(), $"Status mismatch for {table}");
            if (table == "dev_account_contact")
                StringAssert.Contains(Text(res), "dev_account_contact_nn");
        }

        Assert.IsFalse(dependencyChecked, "All protected table checks must fast-fail BEFORE RetrieveDependenciesForDeleteRequest.");
    }

    [TestMethod]
    public async Task Delete_WhenDependenciesExistOrTruncated_BlocksWithoutElicitationOrDelete()
    {
        using var fake = new FakeSdkClient();
        var table = CustomTable("dev_legacyticket");
        var deleteCalled = false;
        var elicitationCalled = false;
        var currentDeps = new EntityCollection([
            DependencyRow(80, "Model-driven App"),
            DependencyRow(10, "Entity Relationship"),
            DependencyRow(60, "System Form")
        ]);

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = table } },
            RetrieveDependenciesForDeleteRequest depReq when depReq.ComponentType == 1 && depReq.ObjectId == table.MetadataId =>
                new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = currentDeps } },
            DeleteEntityRequest => Mark(ref deleteCalled, new DeleteEntityResponse()),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var progress = new List<ProgressNotificationParams>();
        CallToolResult blocked;
        using (McpProgressContext.Begin(CreateReporter(progress, "tok-deps")))
        {
            blocked = await TableDeleteOperation.RunAsync(
                MakeBundle(fake),
                null,
                "dev_legacyticket",
                McpPayload.From(null),
                Accept("dev_legacyticket", _ => elicitationCalled = true),
                CancellationToken.None);
        }

        Assert.IsTrue(blocked.IsError == true, Text(blocked));
        Assert.IsFalse(elicitationCalled);
        Assert.IsFalse(deleteCalled);
        Assert.AreEqual(0, progress.Count);
        var details = blocked.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("blocked_dependencies", details.GetProperty("status").GetString());
        Assert.AreEqual(3, details.GetProperty("dependencyCheck").GetProperty("count").GetInt32());
        StringAssert.Contains(Text(blocked), "Model-driven App: 1");
        StringAssert.Contains(Text(blocked), "Entity Relationship: 1");
        StringAssert.Contains(Text(blocked), "System Form: 1");

        // Truncated (MoreRecords = true, 0 entities) must also block
        currentDeps = new EntityCollection { MoreRecords = true };
        var truncated = await TableDeleteOperation.RunAsync(MakeBundle(fake), null, "dev_legacyticket", McpPayload.From(null), Accept("dev_legacyticket"), CancellationToken.None);
        Assert.IsTrue(truncated.IsError == true);
        Assert.AreEqual("blocked_dependencies", truncated.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.IsTrue(truncated.StructuredContent!.Value.GetProperty("details").GetProperty("dependencyCheck").GetProperty("hasMore").GetBoolean());
        Assert.IsFalse(deleteCalled);
    }

    [TestMethod]
    public async Task Delete_DryRun_ChecksProtectionAndDependencies_AndPreviewsWithRecordCount()
    {
        using var fake = new FakeSdkClient();
        var managedTable = CustomTable("msdyn_locked", isManaged: true);
        var cleanTable = CustomTable("dev_legacyticket", displayName: "Legacy Ticket");
        var activeTable = managedTable;
        var deps = new EntityCollection();
        var deleteCalled = false;
        var elicitationCalled = false;

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = activeTable } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = deps } },
            RetrieveTotalRecordCountRequest => new RetrieveTotalRecordCountResponse
            {
                Results = { ["EntityRecordCountCollection"] = new EntityRecordCountCollection { ["dev_legacyticket"] = 42L } }
            },
            DeleteEntityRequest => Mark(ref deleteCalled, new DeleteEntityResponse()),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        // DryRun still fast-fails managed table
        var dryManaged = await TableDeleteOperation.RunAsync(MakeBundle(fake, dryRun: true), null, "msdyn_locked", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(dryManaged.IsError == true);
        Assert.AreEqual("blocked_managed", dryManaged.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());

        // DryRun still blocks when dependencies exist
        activeTable = cleanTable;
        deps = new EntityCollection([DependencyRow(10, "Entity Relationship")]);
        var dryDeps = await TableDeleteOperation.RunAsync(MakeBundle(fake, dryRun: true), null, "dev_legacyticket", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(dryDeps.IsError == true);
        Assert.AreEqual("blocked_dependencies", dryDeps.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());

        // DryRun previews with record count when clean
        deps = new EntityCollection();
        var progress = new List<ProgressNotificationParams>();
        CallToolResult dryOk;
        using (McpProgressContext.Begin(CreateReporter(progress, "tok-dry")))
        {
            dryOk = await TableDeleteOperation.RunAsync(
                MakeBundle(fake, dryRun: true),
                null,
                "dev_legacyticket",
                McpPayload.From(null),
                Accept("dev_legacyticket", _ => elicitationCalled = true),
                CancellationToken.None);
        }

        Assert.IsFalse(dryOk.IsError == true, Text(dryOk));
        StringAssert.StartsWith(Text(dryOk), "[DryRun] ");
        StringAssert.Contains(Text(dryOk), "42");
        Assert.AreEqual("not_executed", dryOk.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(42L, dryOk.StructuredContent!.Value.GetProperty("estimatedRecordCount").GetInt64());
        Assert.IsFalse(elicitationCalled);
        Assert.IsFalse(deleteCalled);
        Assert.AreEqual(0, progress.Count);
    }

    [TestMethod]
    public async Task Delete_TwoFactorElicitation_UnavailableDeclinedCancelledOrWrongName_ReturnsBlockedAndDoesNotDelete()
    {
        using var fake = new FakeSdkClient();
        var table = CustomTable("dev_legacyticket");
        var deleteCalled = false;

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = table } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            RetrieveTotalRecordCountRequest => throw new InvalidOperationException("Unsupported on elastic table"),
            DeleteEntityRequest => Mark(ref deleteCalled, new DeleteEntityResponse()),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var conn = MakeBundle(fake);
        var progress = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(progress, "tok-blocked")))
        {
            var unavailable = await TableDeleteOperation.RunAsync(conn, null, "dev_legacyticket", McpPayload.From(null), null, CancellationToken.None);
            Assert.IsFalse(unavailable.IsError == true, Text(unavailable));
            StringAssert.StartsWith(Text(unavailable), "[Blocked] ");
            Assert.AreEqual("confirmation_unavailable", unavailable.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsFalse(unavailable.StructuredContent!.Value.GetProperty("executed").GetBoolean());

            var declined = await TableDeleteOperation.RunAsync(conn, null, "dev_legacyticket", McpPayload.From(null), Respond("decline"), CancellationToken.None);
            Assert.IsFalse(declined.IsError == true, Text(declined));
            Assert.AreEqual("confirmation_declined", declined.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsFalse(declined.StructuredContent!.Value.GetProperty("executed").GetBoolean());

            var cancelled = await TableDeleteOperation.RunAsync(conn, null, "dev_legacyticket", McpPayload.From(null), Respond("cancel"), CancellationToken.None);
            Assert.IsFalse(cancelled.IsError == true, Text(cancelled));
            Assert.AreEqual("confirmation_declined", cancelled.StructuredContent!.Value.GetProperty("status").GetString());

            // Checkbox accepted, but typed wrong table logical name -> Blocked!
            var wrongName = await TableDeleteOperation.RunAsync(conn, null, "dev_legacyticket", McpPayload.From(null), Accept("dev_othertable"), CancellationToken.None);
            Assert.IsFalse(wrongName.IsError == true, Text(wrongName));
            StringAssert.StartsWith(Text(wrongName), "[Blocked] ");
            Assert.AreEqual("confirmation_text_mismatch", wrongName.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual("confirmation_text_mismatch", wrongName.StructuredContent!.Value.GetProperty("elicitation").GetProperty("rawOutcome").GetString());
            Assert.IsFalse(wrongName.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        }

        Assert.IsFalse(deleteCalled);
        Assert.AreEqual(0, progress.Count);
    }

    [TestMethod]
    public async Task Delete_TwoFactorElicitationAccepted_DeletesInvalidatesCacheAndEmitsMonotonicProgress()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        using var fake = new FakeSdkClient();
        var table = CustomTable("dev_legacyticket", "dev_LegacyTicket", "Legacy Ticket");
        var deletedRequests = new List<DeleteEntityRequest>();
        var retrieveEntityCalls = 0;

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => HandleRetrieveEntity(),
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            RetrieveTotalRecordCountRequest => new RetrieveTotalRecordCountResponse
            {
                Results = { ["EntityRecordCountCollection"] = new EntityRecordCountCollection { ["dev_legacyticket"] = 7L } }
            },
            DeleteEntityRequest del => HandleDelete(del),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        OrganizationResponse HandleRetrieveEntity()
        {
            retrieveEntityCalls++;
            return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = table } };
        }

        OrganizationResponse HandleDelete(DeleteEntityRequest del)
        {
            deletedRequests.Add(del);
            return new DeleteEntityResponse();
        }

        // Prime EntityParserHelper cache so we can verify invalidation
        _ = EntityParserHelper.ParseFieldsToEntity(fake.Client, "dev_legacyticket", """{"dev_name":"before"}""");

        ElicitRequestParams? capturedPrompt = null;
        var progress = new List<ProgressNotificationParams>();
        CallToolResult result;
        using (McpProgressContext.Begin(CreateReporter(progress, "tok-live")))
        {
            // Pass mixed-case SchemaName to verify case-insensitive exact SchemaName matching
            result = await TableDeleteOperation.RunAsync(
                MakeBundle(fake, env: "uat"),
                null,
                "dev_LegacyTicket",
                McpPayload.From(null),
                Accept("dev_legacyticket", req => capturedPrompt = req),
                CancellationToken.None);
        }

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Success] ");
        Assert.AreEqual("deleted", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(7L, result.StructuredContent!.Value.GetProperty("estimatedRecordCount").GetInt64());

        Assert.IsNotNull(capturedPrompt);
        StringAssert.Contains(capturedPrompt.Message, "dev_legacyticket");
        StringAssert.Contains(capturedPrompt.Message, "uat");
        StringAssert.Contains(capturedPrompt.Message, "Legacy Ticket");
        StringAssert.Contains(capturedPrompt.Message, "7");
        StringAssert.Contains(capturedPrompt.Message, "Cannot be undone");
        Assert.IsTrue(capturedPrompt.RequestedSchema!.Properties.ContainsKey("confirmDeleteTable"));
        Assert.IsTrue(capturedPrompt.RequestedSchema!.Properties.ContainsKey("confirmTableName"));

        var delReq = deletedRequests.Single();
        Assert.AreEqual("dev_legacyticket", delReq.LogicalName);

        // Progress notifications emitted cleanly on 0..100 scale
        Assert.IsTrue(progress.Count >= 3, $"Expected >=3 progress notifications, got {progress.Count}.");
        Assert.IsTrue(progress.All(p => p.Progress.Total == 100f));
        Assert.AreEqual(10f, progress[0].Progress.Progress);
        StringAssert.Contains(progress[0].Progress.Message, "Deleting table 'dev_legacyticket'");
        Assert.AreEqual(100f, progress[^1].Progress.Progress);
        for (var i = 1; i < progress.Count; i++)
            Assert.IsTrue(progress[i].Progress.Progress >= progress[i - 1].Progress.Progress, "Progress must be monotonic.");

        // Cache invalidated -> subsequent ParseFieldsToEntity triggers a new RetrieveEntityRequest
        var callsAfterDelete = retrieveEntityCalls;
        _ = EntityParserHelper.ParseFieldsToEntity(fake.Client, "dev_legacyticket", """{"dev_name":"after"}""");
        Assert.IsTrue(retrieveEntityCalls > callsAfterDelete);
    }

    [TestMethod]
    public async Task Delete_BypassElicitationPolicy_AllowsWhenBypassTrue_AndBlocksWhenBypassFalse()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        using var fake = new FakeSdkClient();
        var table = CustomTable("dev_legacyticket");
        var deleted = false;

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = table } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            RetrieveTotalRecordCountRequest => new RetrieveTotalRecordCountResponse { Results = { ["EntityRecordCountCollection"] = new EntityRecordCountCollection() } },
            DeleteEntityRequest => Mark(ref deleted, new DeleteEntityResponse()),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        // 1. bypassElicitation: false, askUser: null -> blocked
        var blocked = await TableDeleteOperation.RunAsync(
            MakeBundle(fake, bypassElicitation: false),
            null,
            "dev_legacyticket",
            McpPayload.From(null),
            askUser: null,
            CancellationToken.None);

        Assert.IsFalse(blocked.IsError == true, Text(blocked));
        Assert.AreEqual("confirmation_unavailable", blocked.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(blocked.StructuredContent.Value.GetProperty("executed").GetBoolean());
        Assert.IsFalse(deleted);

        // 2. bypassElicitation: true, askUser: null -> bypassed & deleted
        var allowed = await TableDeleteOperation.RunAsync(
            MakeBundle(fake, bypassElicitation: true),
            null,
            "dev_legacyticket",
            McpPayload.From(null),
            askUser: null,
            CancellationToken.None);

        Assert.IsFalse(allowed.IsError == true, Text(allowed));
        Assert.AreEqual("deleted", allowed.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsTrue(deleted);
    }

    [TestMethod]
    public async Task ManageSchemaRouter_RoutesTableDelete_ValidatesPayload_AndSupportsAllSelectors()
    {
        using var fake = new FakeSdkClient();
        var table = CustomTable("dev_legacyticket");
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = table } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            RetrieveTotalRecordCountRequest => new RetrieveTotalRecordCountResponse { Results = { ["EntityRecordCountCollection"] = new EntityRecordCountCollection { ["dev_legacyticket"] = 0L } } },
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var router = new ManageSchemaTool(new SingleResolver(MakeBundle(fake, dryRun: true)));

        // Unrelated table create/update key rejected on delete
        var badKey = await router.InvokeAsync(
            resource: "table",
            action: "delete",
            name: "dev_legacyticket",
            payload: new JsonObject { ["display_name"] = "Nope" });
        Assert.IsTrue(badKey.IsError == true);
        StringAssert.Contains(Text(badKey), "display_name");

        // Invalid action hint lists 'delete'
        var badAction = await router.InvokeAsync(resource: "table", action: "drop", name: "dev_legacyticket");
        Assert.IsTrue(badAction.IsError == true);
        StringAssert.Contains(Text(badAction), "'delete'");

        // Routes via top-level name and entity_name; delete rejects payload selector keys.
        var byName = await router.InvokeAsync(resource: "table", action: "delete", name: "dev_legacyticket");
        Assert.IsFalse(byName.IsError == true, Text(byName));
        StringAssert.StartsWith(Text(byName), "[DryRun] ");

        var byEntityName = await router.InvokeAsync(resource: "table", action: "delete", entity_name: "dev_legacyticket");
        Assert.IsFalse(byEntityName.IsError == true, Text(byEntityName));
        StringAssert.StartsWith(Text(byEntityName), "[DryRun] ");

        var byPayload = await router.InvokeAsync(resource: "table", action: "delete", payload: new JsonObject { ["logical_name"] = "dev_legacyticket" });
        Assert.IsTrue(byPayload.IsError == true);
        StringAssert.Contains(Text(byPayload), "logical_name");
    }

    private static OrganizationResponse Mark(ref bool flag, OrganizationResponse response)
    {
        flag = true;
        return response;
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
