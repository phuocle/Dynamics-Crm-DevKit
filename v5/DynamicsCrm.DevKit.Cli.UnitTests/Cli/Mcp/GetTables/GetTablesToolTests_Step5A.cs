#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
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
public sealed class GetTablesToolTests_Step5A
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _entities = null!;
    private List<string> _writeCalls = null!;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _entities = new List<EntityMetadata>();
        _writeCalls = new List<string>();

        _fake.OnCreate = e => { _writeCalls.Add($"Create:{e.LogicalName}"); return Guid.NewGuid(); };
        _fake.OnUpdate = e => _writeCalls.Add($"Update:{e.LogicalName}");
        _fake.OnDelete = (name, id) => _writeCalls.Add($"Delete:{name}:{id}");

        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = _entities.ToArray() }
            },
            RetrieveEntityRequest r => new RetrieveEntityResponse
            {
                Results =
                {
                    ["EntityMetadata"] = _entities.FirstOrDefault(e => e.LogicalName == r.LogicalName)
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

    // ── L255.2: Table detail exposes entitySetName and metadataId across all detail levels ──

    [TestMethod]
    [DataRow("compact")]
    [DataRow("standard")]
    [DataRow("full")]
    public async Task Detail_ExposesEntitySetNameAndMetadataId_MatchingMetadata(string detailLevel)
    {
        var expectedMetadataId = Guid.Parse("70816501-edb9-4740-a16c-6a5bcbf05d84");
        var account = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Account Name"));
        account.MetadataId = expectedMetadataId;
        SetProp(account, nameof(EntityMetadata.EntitySetName), "accounts");
        _entities.Add(account);

        var result = await NewTool().get_tables(entity_name: "account", detail_level: detailLevel);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, _writeCalls.Count, "inspect_metadata(tables) must issue 0 write requests.");

        var root = Structured(result);
        Assert.AreEqual("detail", root.GetProperty("mode").GetString());
        var table = root.GetProperty("table");
        Assert.AreEqual("account", table.GetProperty("logicalName").GetString());
        Assert.AreEqual("accounts", table.GetProperty("entitySetName").GetString());
        Assert.AreEqual(expectedMetadataId, table.GetProperty("metadataId").GetGuid());
    }

    // ── L255.2: Omits entitySetName and metadataId cleanly when absent/empty ──

    [TestMethod]
    public async Task Detail_OmitsEntitySetNameAndMetadataId_WhenAbsentOrEmpty()
    {
        var custom = TestMetadata.Entity("devkit_bare", "Bare Table", TestMetadata.String("devkit_name", "Name"));
        custom.MetadataId = Guid.Empty;
        SetProp(custom, nameof(EntityMetadata.EntitySetName), "");
        _entities.Add(custom);

        var result = await NewTool().get_tables(entity_name: "devkit_bare", detail_level: "compact");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var table = Structured(result).GetProperty("table");
        Assert.IsFalse(table.TryGetProperty("entitySetName", out _), "Empty EntitySetName must be omitted.");
        Assert.IsFalse(table.TryGetProperty("metadataId", out _), "Guid.Empty MetadataId must be omitted.");
        Assert.AreEqual(0, _writeCalls.Count);
    }

    // ── L255.2: List mode remains stable and unaffected ──

    [TestMethod]
    public async Task List_RemainsStableWhenEntitiesHaveEntitySetNameAndMetadataId()
    {
        var acc = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"));
        acc.MetadataId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        SetProp(acc, nameof(EntityMetadata.EntitySetName), "accounts");

        var con = TestMetadata.Entity("contact", "Contact", TestMetadata.String("fullname", "Full Name"));
        con.MetadataId = Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa");
        SetProp(con, nameof(EntityMetadata.EntitySetName), "contacts");

        _entities.AddRange([acc, con]);

        var result = await NewTool().get_tables();

        Assert.IsFalse(result.IsError == true, result.GetText());
        var root = Structured(result);
        Assert.AreEqual("list", root.GetProperty("mode").GetString());
        Assert.AreEqual(2, root.GetProperty("count").GetInt32());
        var tables = root.GetProperty("tables").EnumerateArray().ToList();
        Assert.AreEqual("account", tables[0].GetProperty("logicalName").GetString());
        Assert.AreEqual("contact", tables[1].GetProperty("logicalName").GetString());
        Assert.AreEqual(0, _writeCalls.Count);
    }
}
