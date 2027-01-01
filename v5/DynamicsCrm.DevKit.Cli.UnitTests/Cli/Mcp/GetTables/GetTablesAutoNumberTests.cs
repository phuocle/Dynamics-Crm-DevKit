using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Shared.Services;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using ModelContextProtocol.Protocol;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetTables;

/// <summary>
/// get_tables exposes the autonumber pattern of string columns as
/// <c>autoNumberFormat</c> (null/omitted for plain text strings) so callers can
/// clone or change the pattern via manage_column.
/// </summary>
[TestClass]
public sealed class GetTablesAutoNumberTests
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _entities = null!;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _entities = new List<EntityMetadata>();
        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = _entities.ToArray() }
            },
            RetrieveEntityRequest r => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = _entities.FirstOrDefault(e => e.LogicalName == r.LogicalName)
                    ?? throw new InvalidOperationException($"Unknown entity '{r.LogicalName}'") }
            },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };
    }

    [TestCleanup]
    public void Dispose() => _fake.Dispose();

    private GetTablesTool NewTool() => new(new MetadataService(_fake.Client));

    private GetTablesTool NewToolWithOrgService() => new GetTablesTool(new MetadataService(_fake.Client)).WithOrgService(_fake.Client);

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static JsonElement AttributeEntry(JsonElement structured, string logicalName) =>
        structured.GetProperty("table").GetProperty("attributes").EnumerateArray()
            .First(a => a.GetProperty("logicalName").GetString() == logicalName);

    [TestMethod]
    public async Task Standard_AutonumberString_ExposesPattern_PlainStringOmitsKey()
    {
        var autonumber = TestMetadata.String("devkit_ticket", "Ticket");
        autonumber.AutoNumberFormat = "TKT-{SEQNUM:5}-{RANDSTRING:3}";
        var plain = TestMetadata.String("name", "Name");
        _entities.Add(TestMetadata.Entity("all_tick", "Ticks", autonumber, plain));

        var result = await NewTool().get_tables(entity_name: "all_tick", detail_level: "standard");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var structured = Structured(result);
        var autoEntry = AttributeEntry(structured, "devkit_ticket");
        Assert.AreEqual("TKT-{SEQNUM:5}-{RANDSTRING:3}", autoEntry.GetProperty("autoNumberFormat").GetString());
        var plainEntry = AttributeEntry(structured, "name");
        Assert.IsFalse(plainEntry.TryGetProperty("autoNumberFormat", out _));
    }

    [TestMethod]
    public async Task Full_AutonumberString_ExposesPattern()
    {
        var autonumber = TestMetadata.String("devkit_code", "Code");
        autonumber.AutoNumberFormat = "CODE-{SEQNUM:6}";
        _entities.Add(TestMetadata.Entity("all_tick", "Ticks", autonumber));

        var result = await NewTool().get_tables(entity_name: "all_tick", detail_level: "full");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual("CODE-{SEQNUM:6}",
            AttributeEntry(Structured(result), "devkit_code").GetProperty("autoNumberFormat").GetString());
    }

    [TestMethod]
    public async Task EmptyPattern_TreatedAsPlainString_KeyOmitted()
    {
        var empty = TestMetadata.String("devkit_blank", "Blank");
        empty.AutoNumberFormat = "";
        _entities.Add(TestMetadata.Entity("all_tick", "Ticks", empty));

        var result = await NewTool().get_tables(entity_name: "all_tick", detail_level: "standard");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsFalse(AttributeEntry(Structured(result), "devkit_blank").TryGetProperty("autoNumberFormat", out _));
    }

    [TestMethod]
    public async Task GetAutoNumberSeed_Success_ReturnsSeedAndSendsNoWriteRequests()
    {
        var autonumber = TestMetadata.String("new_code", "Code");
        autonumber.AutoNumberFormat = "ACC-{SEQNUM:4}";
        _entities.Add(TestMetadata.Entity("account", "Account", autonumber));

        var executedRequests = new List<OrganizationRequest>();
        var baseHandler = _fake.OnExecute;
        _fake.OnExecute = req =>
        {
            executedRequests.Add(req);
            if (req.RequestName == "GetAutoNumberSeed")
            {
                Assert.AreEqual("account", req["EntityName"]);
                Assert.AreEqual("new_code", req["AttributeName"]);
                return new OrganizationResponse
                {
                    ResponseName = "GetAutoNumberSeed",
                    Results = { ["AutoNumberSeedValue"] = 1500L }
                };
            }
            return baseHandler!(req);
        };

        var result = await NewToolWithOrgService().get_auto_number_seed("account", "new_code", "mcp-dev", "dev.crm.dynamics.com");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var structured = Structured(result);
        Assert.AreEqual("auto_number_seed", structured.GetProperty("mode").GetString());
        Assert.AreEqual("account", structured.GetProperty("entityName").GetString());
        Assert.AreEqual("new_code", structured.GetProperty("attributeName").GetString());
        Assert.AreEqual("ACC-{SEQNUM:4}", structured.GetProperty("autoNumberFormat").GetString());
        Assert.AreEqual(1500L, structured.GetProperty("seed").GetInt64());
        Assert.AreEqual("mcp-dev", structured.GetProperty("environment").GetString());
        Assert.AreEqual("dev.crm.dynamics.com", structured.GetProperty("environmentHost").GetString());
        StringAssert.Contains(structured.GetProperty("note").GetString(), "concurrent");
        Assert.IsFalse(executedRequests.Any(r => r.RequestName == "SetAutoNumberSeed"));
        Assert.AreEqual(1, executedRequests.Count(r => r.RequestName == "GetAutoNumberSeed"));
    }

    [TestMethod]
    public async Task GetAutoNumberSeed_LargeSeed_PreservesInt64()
    {
        var autonumber = TestMetadata.String("new_code", "Code");
        autonumber.AutoNumberFormat = "BIG-{SEQNUM:10}";
        _entities.Add(TestMetadata.Entity("account", "Account", autonumber));

        var baseHandler = _fake.OnExecute;
        _fake.OnExecute = req => req.RequestName == "GetAutoNumberSeed"
            ? new OrganizationResponse { ResponseName = "GetAutoNumberSeed", Results = { ["AutoNumberSeedValue"] = 9_876_543_210L } }
            : baseHandler!(req);

        var result = await NewToolWithOrgService().get_auto_number_seed("account", "new_code");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(9_876_543_210L, Structured(result).GetProperty("seed").GetInt64());
    }

    [TestMethod]
    public async Task GetAutoNumberSeed_ZeroSeed_ReturnsZeroDistinctFromError()
    {
        var autonumber = TestMetadata.String("new_code", "Code");
        autonumber.AutoNumberFormat = "Z-{SEQNUM:4}";
        _entities.Add(TestMetadata.Entity("account", "Account", autonumber));

        var baseHandler = _fake.OnExecute;
        _fake.OnExecute = req => req.RequestName == "GetAutoNumberSeed"
            ? new OrganizationResponse { ResponseName = "GetAutoNumberSeed", Results = { ["AutoNumberSeedValue"] = 0L } }
            : baseHandler!(req);

        var result = await NewToolWithOrgService().get_auto_number_seed("account", "new_code");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var structured = Structured(result);
        Assert.AreEqual(0L, structured.GetProperty("seed").GetInt64());
        StringAssert.Contains(structured.GetProperty("note").GetString(), "0");
    }

    [TestMethod]
    public async Task GetAutoNumberSeed_PlainStringColumn_RejectedWithoutSendingSeedRequest()
    {
        var plain = TestMetadata.String("name", "Name");
        _entities.Add(TestMetadata.Entity("account", "Account", plain));

        var seedCalls = 0;
        var baseHandler = _fake.OnExecute;
        _fake.OnExecute = req =>
        {
            if (req.RequestName is "GetAutoNumberSeed" or "SetAutoNumberSeed") seedCalls++;
            return baseHandler!(req);
        };

        var result = await NewToolWithOrgService().get_auto_number_seed("account", "name");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "not an AutoNumber column");
        Assert.AreEqual(0, seedCalls);
    }

    [TestMethod]
    public async Task GetAutoNumberSeed_InvalidNames_ReturnsClearErrors()
    {
        var autonumber = TestMetadata.String("new_code", "Code");
        autonumber.AutoNumberFormat = "C-{SEQNUM:4}";
        _entities.Add(TestMetadata.Entity("account", "Account", autonumber));

        var missingEntity = await NewToolWithOrgService().get_auto_number_seed("", "new_code");
        Assert.IsTrue(missingEntity.IsError == true);

        var missingAttr = await NewToolWithOrgService().get_auto_number_seed("account", "");
        Assert.IsTrue(missingAttr.IsError == true);

        var unknownEntity = await NewToolWithOrgService().get_auto_number_seed("does_not_exist", "new_code");
        Assert.IsTrue(unknownEntity.IsError == true);
        StringAssert.Contains(unknownEntity.GetText(), "was not found");

        var unknownAttr = await NewToolWithOrgService().get_auto_number_seed("account", "missing_col");
        Assert.IsTrue(unknownAttr.IsError == true);
        StringAssert.Contains(unknownAttr.GetText(), "was not found");
    }

    [TestMethod]
    public async Task GetAutoNumberSeed_PermissionDenied_DistinguishedFromZeroAndUnsupported()
    {
        var autonumber = TestMetadata.String("new_code", "Code");
        autonumber.AutoNumberFormat = "C-{SEQNUM:4}";
        _entities.Add(TestMetadata.Entity("account", "Account", autonumber));

        var baseHandler = _fake.OnExecute;
        _fake.OnExecute = req =>
        {
            if (req.RequestName == "GetAutoNumberSeed")
                throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220960, Message = "SecLib::AccessCheckEx2 failed. Principal lacks prvReadAttribute." },
                    new FaultReason("SecLib::AccessCheckEx2 failed. Principal lacks prvReadAttribute."));
            return baseHandler!(req);
        };

        var result = await NewToolWithOrgService().get_auto_number_seed("account", "new_code");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Permission denied");
    }

    [TestMethod]
    public async Task GetAutoNumberSeed_UnsupportedEnvironment_ReturnsDistinctError()
    {
        var autonumber = TestMetadata.String("new_code", "Code");
        autonumber.AutoNumberFormat = "C-{SEQNUM:4}";
        _entities.Add(TestMetadata.Entity("account", "Account", autonumber));

        var baseHandler = _fake.OnExecute;
        _fake.OnExecute = req =>
        {
            if (req.RequestName == "GetAutoNumberSeed")
                throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220933, Message = "Request not supported: GetAutoNumberSeed." },
                    new FaultReason("Request not supported: GetAutoNumberSeed."));
            return baseHandler!(req);
        };

        var result = await NewToolWithOrgService().get_auto_number_seed("account", "new_code");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "not supported");
    }

    [TestMethod]
    public async Task InspectMetadata_Tables_ActionGetAutoNumberSeed_RoutesCorrectlyAndRejectsUnknownAction()
    {
        var autonumber = TestMetadata.String("new_code", "Code");
        autonumber.AutoNumberFormat = "R-{SEQNUM:4}";
        _entities.Add(TestMetadata.Entity("account", "Account", autonumber));

        var baseHandler = _fake.OnExecute;
        _fake.OnExecute = req => req.RequestName == "GetAutoNumberSeed"
            ? new OrganizationResponse { ResponseName = "GetAutoNumberSeed", Results = { ["AutoNumberSeedValue"] = 2026L } }
            : baseHandler!(req);

        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://dev.crm.dynamics.com"));
        var bundle = new ConnectionBundle("mcp-dev", _fake.Client, false, null, _fake.Client, _fake.Client, connInfo, null, new MetadataService(_fake.Client));
        var resolver = A.Fake<IMcpConnectionResolver>();
        A.CallTo(() => resolver.StartupEnvId).Returns("mcp-dev");
        A.CallTo(() => resolver.ResolveAsync(A<string?>._, A<CancellationToken>._)).Returns(Task.FromResult(bundle));
        var router = new InspectMetadataTool(resolver);

        var ok = await router.InvokeAsync(
            resource: "tables",
            name: "account",
            options: new JsonObject { ["action"] = "get_auto_number_seed", ["attribute_name"] = "new_code" });

        Assert.IsFalse(ok.IsError == true, ok.GetText());
        Assert.AreEqual(2026L, Structured(ok).GetProperty("seed").GetInt64());

        var bad = await router.InvokeAsync(
            resource: "tables",
            name: "account",
            options: new JsonObject { ["action"] = "set_auto_number_seed", ["attribute_name"] = "new_code" });

        Assert.IsTrue(bad.IsError == true);
        StringAssert.Contains(bad.GetText(), "Invalid tables action");

        // Reject combining get_auto_number_seed with list/detail parameters
        var withListDetailArgs = await router.InvokeAsync(
            resource: "tables",
            name: "account",
            filter: "new_",
            detail_level: "full",
            max_records: 10,
            options: new JsonObject
            {
                ["action"] = "get_auto_number_seed",
                ["attribute_name"] = "new_code",
                ["custom_only"] = true,
                ["names"] = "account",
                ["table_type"] = "standard",
                ["include_intersect"] = true
            });

        Assert.IsTrue(withListDetailArgs.IsError == true);
        StringAssert.Contains(withListDetailArgs.GetText(), "cannot be combined with list/detail parameter");
    }
}
