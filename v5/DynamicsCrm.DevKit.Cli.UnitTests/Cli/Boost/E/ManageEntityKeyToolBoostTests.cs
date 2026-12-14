#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A.BoostStore;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.E;

[TestClass]
[DoNotParallelize]
public sealed class ManageEntityKeyToolBoostTests
{
    private string _dir = "";

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_boostE_key_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static BoostStore Store(bool managed = false, bool inProgress = false, bool noKey = false, bool noMeta = false)
    {
        var s = new BoostStore();
        s.ExecuteOverride = req =>
        {
            if (req is RetrieveEntityRequest r)
            {
                if (noMeta) return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = null } };
                var md = new EntityMetadata { LogicalName = r.LogicalName };
                typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(md, new AttributeMetadata[]
                {
                    new StringAttributeMetadata("code") { LogicalName = "code" },
                    new MemoAttributeMetadata("notes") { LogicalName = "notes" },
                });
                if (!noKey)
                {
                    var key = new EntityKeyMetadata
                    {
                        LogicalName = "new_k1",
                        SchemaName = "new_K1",
                        KeyAttributes = new[] { "code" },
                        MetadataId = Guid.NewGuid(),
                    };
                    typeof(EntityKeyMetadata).GetProperty("IsManaged")!.SetValue(key, managed);
                    typeof(EntityKeyMetadata).GetProperty("EntityKeyIndexStatus")!.SetValue(key, inProgress ? EntityKeyIndexStatus.InProgress : EntityKeyIndexStatus.Active);
                    typeof(EntityMetadata).GetProperty("Keys")!.SetValue(md, new[] { key });
                }
                return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = md } };
            }
            if (req is RetrieveDependenciesForDeleteRequest)
                return new RetrieveDependenciesForDeleteResponse { Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() } };
            if (req is CreateEntityKeyRequest)
                return new CreateEntityKeyResponse { Results = new ParameterCollection { ["EntityKeyId"] = Guid.NewGuid() } };
            return null;
        };
        return s;
    }

    private Task<CallToolResult> Run(BoostStore s, string action, string? entity = "account", string? key = null, string? solution = null,
        JsonObject? payload = null, bool dry = false, bool bypass = true,
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ask = null) =>
        ManageEntityKeyTool.RunAsync(s.Bundle(dry, bypass), action, entity, key, solution, P(payload), CancellationToken.None, ask,
            () => Task.FromResult(_dir));

    private static JsonObject Create(params string[] attrs) => new()
    {
        ["display_name"] = "Key One",
        ["key_attributes"] = new JsonArray(attrs.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
    };

    [TestMethod]
    public async Task Create_DataverseRejectsKey_ReturnsFailureWithReason()
    {
        using var store = Store(noKey: true);
        var execute = store.ExecuteOverride;
        store.ExecuteOverride = request => request is CreateEntityKeyRequest
            ? throw new InvalidOperationException("Key creation blocked.")
            : execute!(request);

        var result = await Run(store, "create", payload: Create("code"));

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "Key creation blocked.");
        var request = store.Executed.OfType<CreateEntityKeyRequest>().Single();
        Assert.AreEqual("account", request.EntityName);
        CollectionAssert.AreEqual(new[] { "code" }, request.EntityKey.KeyAttributes);
    }

    [TestMethod]
    public async Task Validation_And_ReadPaths()
    {
        using var s = Store();
        Assert.AreEqual(true, (await Run(s, "bogus")).IsError);
        Assert.AreEqual(true, (await Run(s, "list", entity: null)).IsError);
        Assert.AreNotEqual(true, (await Run(s, "list")).IsError);
        Assert.AreEqual(true, (await Run(s, "detail")).IsError);
        Assert.AreEqual(true, (await Run(s, "detail", key: "zzz")).IsError);
        Assert.AreNotEqual(true, (await Run(s, "detail", key: "new_k1")).IsError);
        Assert.AreEqual(true, (await Run(s, "delete")).IsError);
        Assert.AreEqual(true, (await Run(s, "reactivate")).IsError);
    }

    [TestMethod]
    public async Task Create_Paths()
    {
        using var s = Store();
        Assert.AreEqual(true, (await Run(s, "create", payload: new JsonObject())).IsError);
        Assert.AreEqual(true, (await Run(s, "create", payload: new JsonObject { ["display_name"] = "x" })).IsError);
        Assert.AreEqual(true, (await Run(s, "create", payload: Create("a", "a"))).IsError);
        Assert.AreEqual(true, (await Run(s, "create", payload: Create("missing"))).IsError);
        Assert.AreEqual(true, (await Run(s, "create", payload: Create("notes"))).IsError);
        Assert.AreEqual(true, (await Run(s, "create", key: "x", payload: Create("code").Also(o => o["logical_name"] = "y"))).IsError);
        Assert.AreEqual(true, (await Run(s, "create", payload: Create("code").Also(o => o["schema_name"] = "bad name!"))).IsError);
        Assert.AreEqual(true, (await Run(s, "create", payload: Create("code").Also(o => o["schema_name"] = "new_k1"))).IsError);
        Assert.AreEqual(true, (await Run(s, "create", payload: Create("code").Also(o => { o["schema_name"] = "new_Other"; o["logical_name"] = "zzz"; }))).IsError);
        Assert.AreEqual(true, (await Run(s, "create", solution: "nosol", payload: Create("code"))).IsError);
        Assert.AreEqual("not_executed", Status(await Run(s, "create", payload: Create("code"), dry: true)));
        var ok = await Run(s, "create", payload: Create("code"));
        Assert.AreNotEqual(true, ok.IsError, Text(ok));
        Assert.AreEqual("created", Status(ok));
        var named = await Run(s, "create", key: "new_second", payload: Create("code"));
        Assert.AreNotEqual(true, named.IsError, Text(named));
        using var nometa = Store(noMeta: true);
        Assert.AreEqual(true, (await Run(nometa, "create", payload: Create("code"))).IsError);
    }

    [TestMethod]
    public async Task Delete_Reactivate_Undo()
    {
        using (var s = Store(noKey: true))
            Assert.AreEqual(true, (await Run(s, "delete", key: "new_k1")).IsError);
        using (var s = Store(managed: true))
            Assert.AreEqual(true, (await Run(s, "delete", key: "new_k1")).IsError);
        using (var s = Store(inProgress: true))
            Assert.AreEqual(true, (await Run(s, "delete", key: "new_k1")).IsError);

        using var ok = Store();
        Assert.AreEqual("not_executed", Status(await Run(ok, "delete", key: "new_k1", dry: true)));
        var declined = await Run(ok, "delete", key: "new_k1", bypass: false, ask: Decline());
        Assert.AreNotEqual("deleted", Struct(declined).TryGetProperty("status", out var st) ? st.GetString() : null);
        var del = await Run(ok, "delete", key: "new_k1");
        Assert.AreNotEqual(true, del.IsError, Text(del));
        var backup = Struct(del).GetProperty("backupPath").GetString()!;

        Assert.AreEqual("not_executed", Status(await Run(ok, "reactivate", key: "new_k1", dry: true)));
        Assert.AreEqual("reactivated", Status(await Run(ok, "reactivate", key: "new_k1")));

        Assert.AreEqual(true, (await Run(ok, "undo", entity: null)).IsError);
        Assert.AreEqual(true, (await Run(ok, "undo", entity: null, payload: new JsonObject { ["backup_path"] = Path.Combine(_dir, "none.key.json") })).IsError);
        Assert.AreEqual(true, (await Run(ok, "undo", entity: "contact", payload: new JsonObject { ["backup_path"] = backup })).IsError);
        Assert.AreEqual(true, (await Run(ok, "undo", entity: null, solution: "nosol", payload: new JsonObject { ["backup_path"] = backup })).IsError);
        Assert.AreEqual("not_executed", Status(await Run(ok, "undo", entity: null, payload: new JsonObject { ["backup_path"] = backup }, dry: true)));
        var undo = await Run(ok, "undo", entity: "account", payload: new JsonObject { ["backup_path"] = backup });
        Assert.AreNotEqual(true, undo.IsError, Text(undo));
        Assert.AreEqual("undone", Status(undo));
    }
}

internal static class JsonObjectExt
{
    public static JsonObject Also(this JsonObject o, Action<JsonObject> a) { a(o); return o; }
}
