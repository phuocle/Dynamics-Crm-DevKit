#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A.BoostStore;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.C;

[TestClass]
[DoNotParallelize]
public sealed class AuditConfigurationOperationsBoostTests
{
    private static readonly Guid RecId = Guid.NewGuid();

    private static BoostStore Seed(bool orgAudit = false, bool userAccess = false, bool tableAudit = false,
        bool tableCanChange = true, bool colAudit = false, bool colCanChange = true)
    {
        var s = new BoostStore();
        s.List("organization").Add(new Entity("organization", Guid.NewGuid())
        {
            ["isauditenabled"] = orgAudit,
            ["isuseraccessauditenabled"] = userAccess,
            ["auditretentionperiodv2"] = 30
        });
        var meta = new EntityMetadata
        {
            LogicalName = "account",
            SchemaName = "Account",
            MetadataId = Guid.NewGuid(),
            IsAuditEnabled = new BooleanManagedProperty(tableAudit) { CanBeChanged = tableCanChange }
        };
        var custom = new EntityMetadata
        {
            LogicalName = "new_thing",
            SchemaName = "new_Thing",
            MetadataId = Guid.NewGuid(),
            IsAuditEnabled = new BooleanManagedProperty(true)
        };
        var attr = new StringAttributeMetadata
        {
            LogicalName = "name",
            IsAuditEnabled = new BooleanManagedProperty(colAudit) { CanBeChanged = colCanChange }
        };
        var attr2 = new StringAttributeMetadata
        {
            LogicalName = "telephone1",
            IsAuditEnabled = new BooleanManagedProperty(colAudit)
        };
        typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(meta, new AttributeMetadata[] { attr, attr2 });
        typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(meta, false);
        typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(custom, true);
        s.ExecuteOverride = req =>
        {
            switch (req)
            {
                case RetrieveAllEntitiesRequest:
                    return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { meta, custom } } };
                case RetrieveEntityRequest:
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } };
                case UpdateEntityRequest update:
                    meta.IsAuditEnabled = update.Entity.IsAuditEnabled;
                    return new UpdateEntityResponse();
                case DeleteRecordChangeHistoryRequest:
                    return new DeleteRecordChangeHistoryResponse { Results = { ["DeletedEntriesCount"] = 3 } };
                case DeleteAuditDataRequest:
                    return new DeleteAuditDataResponse { Results = { ["PartitionsDeleted"] = 2 } };
                case BulkDeleteRequest:
                    return new BulkDeleteResponse { Results = { ["JobId"] = Guid.NewGuid() } };
            }
            return null;
        };
        return s;
    }

    private static Task<CallToolResult> Run(BoostStore s, string action, string? target = null, string? entity = null,
        JsonObject? payload = null, bool dryRun = false, bool bypass = true,
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ask = null) =>
        AuditConfigurationOperations.RunAsync(s.Bundle(dryRun, bypass), action, target, entity, P(payload), ask, CancellationToken.None);

    [TestMethod]
    public async Task Status_Org_Table_And_Invalid()
    {
        using var s = Seed(orgAudit: true, tableAudit: true, colAudit: true);
        StringAssert.Contains(Text(await Run(s, "bogus")), "Invalid action");

        var org = await Run(s, "");
        Assert.AreNotEqual(true, org.IsError);
        Assert.AreEqual(2, Struct(org).GetProperty("auditedTableCount").GetInt32());

        var custom = await Run(s, "status", payload: new JsonObject { ["custom_only"] = true });
        Assert.AreEqual(1, Struct(custom).GetProperty("auditedTableCount").GetInt32());

        var tbl = await Run(s, "status", entity: "account");
        Assert.AreEqual(2, Struct(tbl).GetProperty("table").GetProperty("auditedColumnCount").GetInt32());

        var missing = await Run(s, "status", target: "zzz_nothing");
        Assert.AreEqual(true, missing.IsError);
    }

    [TestMethod]
    public async Task SetOrg_Paths()
    {
        using var s = Seed(orgAudit: true);
        Assert.AreEqual(true, (await Run(s, "set_org")).IsError);
        Assert.AreEqual(true, (await Run(s, "set_org", payload: new JsonObject { ["is_audit_enabled"] = "x" })).IsError);

        var same = await Run(s, "set_org", payload: new JsonObject { ["is_audit_enabled"] = true });
        Assert.AreEqual("no_changes", Status(same));

        var dry = await Run(s, "set_org", payload: new JsonObject { ["is_audit_enabled"] = false }, dryRun: true);
        Assert.AreEqual(true, Struct(dry).GetProperty("requiresConfirmation").GetBoolean());

        var off = await Run(s, "set_org", payload: new JsonObject { ["is_audit_enabled"] = false, ["is_user_access_audit_enabled"] = true });
        Assert.AreEqual("updated", Status(off));
        Assert.AreEqual(1, s.Updated.Count);

        var declined = await Run(s, "set_org", payload: new JsonObject { ["is_audit_enabled"] = false }, bypass: false, ask: Decline());
        Assert.AreNotEqual("updated", Status(declined));

        using var s2 = Seed(orgAudit: false);
        var on = await Run(s2, "set_org", payload: new JsonObject { ["is_audit_enabled"] = true });
        Assert.AreEqual("updated", Status(on));

        using var s3 = Seed();
        s3.IsAdmin = false;
        var denied = await Run(s3, "set_org", payload: new JsonObject { ["is_audit_enabled"] = true });
        Assert.AreEqual(true, denied.IsError);

        using var s4 = new BoostStore();
        Assert.AreEqual(true, (await Run(s4, "set_org", payload: new JsonObject { ["is_audit_enabled"] = true })).IsError);
    }

    [TestMethod]
    public async Task SetTable_Paths()
    {
        using var s = Seed(tableAudit: false);
        Assert.AreEqual(true, (await Run(s, "set_table")).IsError);
        Assert.AreEqual(true, (await Run(s, "set_table", target: "account")).IsError);
        Assert.AreEqual(true, (await Run(s, "set_table", target: "zzz_none", payload: new JsonObject { ["is_audit_enabled"] = true })).IsError);

        var dry = await Run(s, "set_table", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        var ok = await Run(s, "set_table", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true });
        Assert.AreEqual("updated", Status(ok));
        Assert.IsTrue(s.Executed.Any(r => r is UpdateEntityRequest));
        Assert.IsTrue(s.Executed.Any(r => r is PublishXmlRequest));

        var same = await Run(s, "set_table", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true });
        Assert.AreEqual("no_changes", Status(same));

        using var locked = Seed(tableAudit: false, tableCanChange: false);
        Assert.AreEqual(true, (await Run(locked, "set_table", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true })).IsError);

        using var on = Seed(tableAudit: true);
        var declined = await Run(on, "set_table", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = false }, bypass: false, ask: Decline());
        Assert.AreNotEqual("updated", Status(declined));
        var off = await Run(on, "set_table", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = false, ["publish"] = false });
        Assert.AreEqual("updated", Status(off));

        using var notAdmin = Seed(tableAudit: false);
        notAdmin.IsAdmin = false;
        Assert.AreEqual(true, (await Run(notAdmin, "set_table", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true })).IsError);
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public async Task SetColumn_RouterReportsActualPublish(bool? publish, bool fail)
    {
        using var store = Seed();
        var execute = store.ExecuteOverride;
        store.ExecuteOverride = req => fail && req is PublishXmlRequest
            ? throw new InvalidOperationException("Publish fault")
            : execute!(req);
        var payload = new JsonObject { ["is_audit_enabled"] = true, ["columns"] = new JsonArray("name") };
        if (publish.HasValue) payload["publish"] = publish.Value;
        var router = new ManageAdminTool(DraftFixture.Resolver(store.Bundle(false, true)));
        var result = await router.InvokeAsync(resource: "audit", action: "set_column", entity_name: "account", payload: payload);
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(fail ? "updated_publish_failed" : "updated", Status(result));
        Assert.AreEqual(publish != false && !fail, result.StructuredContent!.Value.GetProperty("published").GetBoolean());
        Assert.AreEqual(publish == false ? 0 : 1, store.Executed.Count(req => req is PublishXmlRequest));
        Assert.AreEqual(1, store.Executed.Count(req => req is UpdateAttributeRequest));
    }

    [TestMethod]
    public async Task SetColumn_Paths()
    {
        using var s = Seed(colAudit: false);
        Assert.AreEqual(true, (await Run(s, "set_column")).IsError);
        Assert.AreEqual(true, (await Run(s, "set_column", entity: "account")).IsError);
        Assert.AreEqual(true, (await Run(s, "set_column", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true })).IsError);
        Assert.AreEqual(true, (await Run(s, "set_column", entity: "zzz_none", payload: new JsonObject { ["is_audit_enabled"] = true, ["columns"] = new JsonArray("name") })).IsError);

        var notFound = await Run(s, "set_column", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true, ["columns"] = new JsonArray("zzz") });
        StringAssert.Contains(Text(notFound), "not found");

        var dry = await Run(s, "set_column", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true, ["columns"] = new JsonArray("name", "telephone1") }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        var ok = await Run(s, "set_column", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true, ["columns"] = new JsonArray("name", "telephone1", "NAME") });
        Assert.AreEqual("updated", Status(ok));
        Assert.AreEqual(2, s.Executed.Count(r => r is UpdateAttributeRequest));

        var noop = await Run(s, "set_column", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true, ["columns"] = new JsonArray("name") });
        Assert.AreEqual("no_changes", Status(noop));

        using var locked = Seed(colAudit: false, colCanChange: false);
        Assert.AreEqual(true, (await Run(locked, "set_column", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true, ["columns"] = new JsonArray("name") })).IsError);

        using var on = Seed(colAudit: true);
        var declined = await Run(on, "set_column", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = false, ["columns"] = new JsonArray("telephone1") }, bypass: false, ask: Decline());
        Assert.AreNotEqual("updated", Status(declined));
        var off = await Run(on, "set_column", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = false, ["columns"] = new JsonArray("telephone1"), ["publish"] = false });
        Assert.AreEqual("updated", Status(off));

        on.IsAdmin = false;
        Assert.AreEqual(true, (await Run(on, "set_column", entity: "account", payload: new JsonObject { ["is_audit_enabled"] = true, ["columns"] = new JsonArray("telephone1") })).IsError);
    }

    [TestMethod]
    public async Task DeleteRecordHistory_Paths()
    {
        using var s = Seed();
        Assert.AreEqual(true, (await Run(s, "delete_record_history", target: RecId.ToString())).IsError);
        Assert.AreEqual(true, (await Run(s, "delete_record_history", entity: "account", target: "not-a-guid")).IsError);
        Assert.AreEqual(true, (await Run(s, "delete_record_history", entity: "zzz_none", target: RecId.ToString())).IsError);

        var dry = await Run(s, "delete_record_history", entity: "account", target: RecId.ToString(), dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        var fromPayload = await Run(s, "delete_record_history", entity: "account", payload: new JsonObject { ["record_id"] = RecId.ToString() });
        Assert.AreEqual("deleted", Status(fromPayload));
        Assert.AreEqual(3, Struct(fromPayload).GetProperty("deletedEntriesCount").GetInt32());

        var declined = await Run(s, "delete_record_history", entity: "account", target: RecId.ToString(), bypass: false, ask: Decline());
        Assert.AreNotEqual("deleted", Status(declined));

        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "delete_record_history", entity: "account", target: RecId.ToString())).IsError);
    }

    [TestMethod]
    public async Task PurgeLogs_Validation()
    {
        using var s = Seed();
        Assert.AreEqual(true, (await Run(s, "purge_logs")).IsError);
        Assert.AreEqual(true, (await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3, ["before_date"] = "2020-01-01" })).IsError);
        Assert.AreEqual(true, (await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 0 })).IsError);
        Assert.AreEqual(true, (await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = "x" })).IsError);
        Assert.AreEqual(true, (await Run(s, "purge_logs", payload: new JsonObject { ["before_date"] = "garbage" })).IsError);
        Assert.AreEqual(true, (await Run(s, "purge_logs", payload: new JsonObject { ["before_date"] = "2999-01-01" })).IsError);
        Assert.AreEqual(true, (await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3, ["mode"] = "weird" })).IsError);
        Assert.AreEqual(true, (await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3, ["job_name"] = new string('x', 300) })).IsError);
        Assert.AreEqual("no_matches", Status(await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3 })));
    }

    [TestMethod]
    public async Task PurgeLogs_Preview_Execute_Partitions()
    {
        using var s = Seed();
        s.List("audit").Add(new Entity("audit", Guid.NewGuid()));

        var preview = await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3 });
        Assert.AreEqual("preview", Status(preview));

        var dry = await Run(s, "purge_logs", payload: new JsonObject { ["before_date"] = "2020-01-01T00:00:00Z", ["preview"] = false, ["mode"] = "partitions" }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        var bulk = await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3, ["preview"] = false, ["job_name"] = "J" });
        Assert.AreEqual("submitted", Status(bulk));

        var parts = await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3, ["preview"] = false, ["mode"] = "partitions" });
        Assert.AreEqual("deleted", Status(parts));
        Assert.AreEqual(2, Struct(parts).GetProperty("partitionsDeleted").GetInt32());

        var declinedBulk = await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3, ["preview"] = false }, bypass: false, ask: Decline());
        Assert.AreNotEqual("submitted", Status(declinedBulk));
        var declinedParts = await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3, ["preview"] = false, ["mode"] = "partitions" }, bypass: false, ask: Decline());
        Assert.AreNotEqual("deleted", Status(declinedParts));

        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "purge_logs", payload: new JsonObject { ["older_than_days"] = 3, ["preview"] = false })).IsError);
    }
}
