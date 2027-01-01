#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class SearchIndexOperationsTests_Step12
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("test", fake.Client, dryRun, null, fake.Client, null, null, null, null, null);

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static OrganizationResponse SearchStatusResponse(string json) =>
        new() { Results = { ["response"] = json } };

    [TestMethod]
    public async Task L509_2_SearchStatus_OrgAndTableScope_Provisioned_ZeroWrites()
    {
        var writes = 0;
        var acc = TestMetadata.Entity("account", "Account");
        var statusJson = """
            {
              "status": "provisioned",
              "lockboxstatus": "disabled",
              "cmkstatus": "disabled",
              "entitystatusinfo": [
                { "entitylogicalname": "account", "primaryname": "Account", "entitystatus": "EntitySyncComplete", "lastdatasynctimestamp": "2026-12-23T01:00:00Z" },
                { "entitylogicalname": "contact", "primaryname": "Contact", "entitystatus": "EntitySyncComplete", "lastdatasynctimestamp": "2026-12-23T01:05:00Z" }
              ]
            }
            """;

        using var fake = new FakeSdkClient();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { acc } } },
            OrganizationRequest r when r.RequestName == "searchstatus" => SearchStatusResponse(statusJson),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestName}")
        };

        var conn = MakeBundle(fake);

        // Org scope
        var orgRes = await SearchIndexOperations.RunAsync(conn, "search_status", null, null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(orgRes.IsError == true, orgRes.GetText());
        var orgSc = Structured(orgRes);
        Assert.AreEqual("provisioned", orgSc.GetProperty("provisioningState").GetString());
        Assert.IsFalse(orgSc.GetProperty("reindexSupported").GetBoolean());
        Assert.IsFalse(orgSc.GetProperty("isIndexing").GetBoolean());
        Assert.AreEqual(2, orgSc.GetProperty("entityCount").GetInt32());
        Assert.AreEqual(0, orgSc.GetProperty("writesPerformed").GetInt32());

        // Table scope
        var tblRes = await SearchIndexOperations.RunAsync(conn, "search_status", null, "account", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(tblRes.IsError == true, tblRes.GetText());
        var tblSc = Structured(tblRes);
        Assert.AreEqual("account", tblSc.GetProperty("scope").GetString());
        Assert.AreEqual("EntitySyncComplete", tblSc.GetProperty("tableStatus").GetProperty("entityStatus").GetString());
        Assert.IsFalse(tblSc.GetProperty("reindexSupported").GetBoolean());
        Assert.IsFalse(tblSc.GetProperty("isIndexing").GetBoolean());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task L509_2_Reindex_WhenTableAlreadyIndexing_ReturnsProgressWithoutDuplicateTrigger_ZeroWrites()
    {
        var writes = 0;
        var searchStatusCalls = 0;
        var acc = TestMetadata.Entity("account", "Account");
        var statusJson = """
            {
              "status": "provisioned",
              "entitystatusinfo": [
                { "entitylogicalname": "account", "primaryname": "Account", "entitystatus": "InitialSyncInProgress", "lastdatasynctimestamp": "2026-12-23T01:00:00Z" }
              ]
            }
            """;

        using var fake = new FakeSdkClient();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { acc } } },
            OrganizationRequest r when r.RequestName == "searchstatus" => (++searchStatusCalls > 0) ? SearchStatusResponse(statusJson) : throw new InvalidOperationException(),
            _ => throw new InvalidOperationException($"Unexpected write/request: {req.RequestName}")
        };

        var res = await SearchIndexOperations.RunAsync(MakeBundle(fake), "reindex", null, "account", McpPayload.From(null), null, CancellationToken.None);
        var sc = Structured(res);
        Assert.AreEqual("already_indexing", sc.GetProperty("status").GetString());
        Assert.AreEqual("account", sc.GetProperty("scope").GetString());
        Assert.AreEqual("InitialSyncInProgress", sc.GetProperty("entityStatus").GetString());
        Assert.IsTrue(sc.GetProperty("isIndexing").GetBoolean());
        Assert.IsFalse(sc.GetProperty("reindexSupported").GetBoolean());
        Assert.IsFalse(sc.GetProperty("executed").GetBoolean());
        Assert.AreEqual(1, searchStatusCalls, "Should only read status once without sending duplicate trigger requests.");
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task L509_2_Reindex_WhenProvisionedComplete_BlockedAsUnsupported_NeverTogglesSearchOrQuickFind_ZeroWrites()
    {
        var writes = 0;
        var acc = TestMetadata.Entity("account", "Account");
        var statusJson = """
            {
              "status": "provisioned",
              "entitystatusinfo": [
                { "entitylogicalname": "account", "primaryname": "Account", "entitystatus": "EntitySyncComplete" }
              ]
            }
            """;

        using var fake = new FakeSdkClient();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { acc } } },
            OrganizationRequest r when r.RequestName == "searchstatus" => SearchStatusResponse(statusJson),
            _ => throw new InvalidOperationException($"Must never invoke write/toggle request: {req.RequestName}")
        };

        var res = await SearchIndexOperations.RunAsync(MakeBundle(fake), "reindex", null, "account", McpPayload.From(null), null, CancellationToken.None);
        var sc = Structured(res);
        Assert.AreEqual("unsupported", sc.GetProperty("status").GetString());
        Assert.AreEqual("provisioned", sc.GetProperty("provisioningState").GetString());
        Assert.AreEqual("EntitySyncComplete", sc.GetProperty("entityStatus").GetString());
        Assert.IsFalse(sc.GetProperty("reindexSupported").GetBoolean());
        Assert.IsFalse(sc.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task L509_2_Reindex_WhenNotProvisioned_AndWhenApiUnavailable_ZeroWrites()
    {
        var writes = 0;
        var acc = TestMetadata.Entity("account", "Account");

        // 1. Not provisioned
        using var fakeNotProv = new FakeSdkClient();
        fakeNotProv.OnUpdate = _ => { writes++; };
        fakeNotProv.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { acc } } },
            OrganizationRequest r when r.RequestName == "searchstatus" => SearchStatusResponse("""{"status":"notprovisioned","entitystatusinfo":[]}"""),
            _ => throw new InvalidOperationException($"Unexpected: {req.RequestName}")
        };

        var notProvRes = await SearchIndexOperations.RunAsync(MakeBundle(fakeNotProv), "reindex", null, null, McpPayload.From(null), null, CancellationToken.None);
        var notProvSc = Structured(notProvRes);
        Assert.AreEqual("not_provisioned", notProvSc.GetProperty("status").GetString());
        Assert.IsFalse(notProvSc.GetProperty("reindexSupported").GetBoolean());
        Assert.IsFalse(notProvSc.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, writes);

        // 2. API unavailable (older org / missing searchstatus message)
        using var fakeNoApi = new FakeSdkClient();
        fakeNoApi.OnUpdate = _ => { writes++; };
        fakeNoApi.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { acc } } },
            OrganizationRequest r when r.RequestName == "searchstatus" => throw new InvalidOperationException("Request searchstatus is not supported."),
            _ => throw new InvalidOperationException($"Unexpected: {req.RequestName}")
        };

        var noApiStatus = await SearchIndexOperations.RunAsync(MakeBundle(fakeNoApi), "search_status", null, null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(noApiStatus.IsError == true, noApiStatus.GetText());
        Assert.AreEqual("api_unavailable", Structured(noApiStatus).GetProperty("status").GetString());
        Assert.IsFalse(Structured(noApiStatus).GetProperty("apiAvailable").GetBoolean());

        var noApiReindex = await SearchIndexOperations.RunAsync(MakeBundle(fakeNoApi, dryRun: true), "reindex", null, "account", McpPayload.From(null), null, CancellationToken.None);
        var noApiSc = Structured(noApiReindex);
        Assert.AreEqual("unsupported", noApiSc.GetProperty("status").GetString());
        Assert.AreEqual("api_unavailable", noApiSc.GetProperty("reason").GetString());
        Assert.IsTrue(noApiSc.GetProperty("dryRun").GetBoolean());
        Assert.IsFalse(noApiSc.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, writes);
    }
}
