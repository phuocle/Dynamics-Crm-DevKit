using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageColumn;

[TestClass]
public sealed class ColumnVisualizationTests
{
    private const string HeatMap = "e7f8a9b0-c1d2-4e3f-5a6b-7c8d9e0f1a2b";
    private readonly FakeSdkClient _fake = new();
    private readonly FakeMetadataExecutors _metadata = new();
    private readonly List<Entity> _rows = [];
    private readonly List<OrganizationRequest> _writes = [];
    private readonly List<QueryExpression> _reads = [];
    private readonly List<Guid> _deleted = [];
    private readonly Guid _scoreId = Guid.NewGuid();

    [TestInitialize]
    public void Setup()
    {
        var score = TestMetadata.Integer("dev_score", "Score");
        score.MetadataId = _scoreId;
        _metadata.Entities.Add(TestMetadata.Entity("account", "Account", score));
        var publisher = new Entity("publisher", Guid.NewGuid()) { ["customizationprefix"] = "dev" };
        var solution = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "DevKit", ["friendlyname"] = "DevKit", ["publisherid"] = publisher.ToEntityReference()
        };
        _fake.OnRetrieve = (_, _, _) => publisher;
        _fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression q)
            {
                if (q.EntityName == "solution") return new EntityCollection([solution]);
                if (q.EntityName == "publisher") return new EntityCollection([publisher]);
                if (q.EntityName == "controlconfiguration")
                {
                    _reads.Add(q);
                    return new EntityCollection(_rows);
                }
            }
            return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);
        };
        _fake.OnExecute = request =>
        {
            if (request is not (CreateRequest or UpdateRequest)) return _metadata.Execute(request);
            _writes.Add(request);
            return new OrganizationResponse();
        };
        _fake.OnDelete = (name, id) =>
        {
            Assert.AreEqual("controlconfiguration", name);
            _deleted.Add(id);
        };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private ManageSchemaTool Router(bool dryRun = false)
    {
        var resolver = A.Fake<IMcpConnectionResolver>();
        var info = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => info.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        var bundle = new ConnectionBundle("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
            info, null!, new MetadataService(_fake.Client));
        A.CallTo(() => resolver.StartupEnvId).Returns("default");
        A.CallTo(() => resolver.ResolveAsync(A<string?>._, A<CancellationToken>._)).Returns(Task.FromResult(bundle));
        return new ManageSchemaTool(resolver);
    }

    private Task<CallToolResult> Set(string value, bool dryRun = false) =>
        Router(dryRun).InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_score",
            payload: new JsonObject { ["visualization"] = value, ["publish"] = false });

    private void SetColumn(AttributeMetadata column)
    {
        column.MetadataId = _scoreId;
        _metadata.Entities[0] = TestMetadata.Entity("account", "Account", column);
    }

    private Entity Existing(string type = HeatMap) => new("controlconfiguration", Guid.NewGuid())
    {
        ["attribute"] = new EntityReference("attribute", _scoreId),
        ["metadatajson"] = new JsonObject { ["type"] = type, ["other"] = 42 }.ToJsonString()
    };

    [TestMethod]
    [DataRow("Heat Map", "HeatMap", HeatMap)]
    [DataRow("LineChart", "LineChart", "a1b2c3d4-e5f6-7890-abcd-ef1234567890")]
    [DataRow("radial dial", "RadialDial", "c3d4e5f6-a7b8-9012-cdef-345678901234")]
    [DataRow("StarRating", "StarRating", "b5e4c3d2-f1a0-4e2b-8a7c-9d3f5c1e6b04")]
    public async Task SetRenderer_UsesMakerBindingWithoutUpdatingAttribute(string input, string expected, string type)
    {
        if (expected == "LineChart")
            SetColumn(TestMetadata.String("dev_score"));
        var result = await Set(input);
        Assert.IsFalse(result.IsError == true, result.GetText());
        var change = result.StructuredContent!.Value.GetProperty("changes").GetProperty("visualization");
        Assert.AreEqual("None", change.GetProperty("oldValue").GetString());
        Assert.AreEqual(expected, change.GetProperty("newValue").GetString());
        var conditions = _reads.Single().Criteria.Conditions.ToDictionary(c => c.AttributeName, c => c.Values.Single());
        Assert.AreEqual("account", conditions["entitylogicalname"]);
        Assert.AreEqual(_scoreId, conditions["attribute"]);
        var row = ((CreateRequest)_writes.Single()).Target;
        Assert.AreEqual("controlconfiguration", row.LogicalName);
        Assert.AreEqual("account", row["entitylogicalname"]);
        Assert.AreEqual(_scoreId, ((EntityReference)row["attribute"]).Id);
        Assert.AreEqual("msdyn_account_dev_score_customrenderers", row["uniquename"]);
        Assert.AreEqual(type, JsonNode.Parse((string)row["metadatajson"])!["type"]!.ToString());
        Assert.AreEqual(0, _metadata.Updated.Count);
    }

    [TestMethod]
    public async Task ChangeAndClear_PreserveSettingsAndRespectDryRun()
    {
        _rows.Add(Existing());
        var preview = await Set("None", true);
        StringAssert.Contains(preview.GetText(), "HeatMap -> None");
        Assert.AreEqual(0, _deleted.Count);
        var same = await Set("HeatMap");
        Assert.AreEqual("unchanged", same.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, _writes.Count);
        var update = await Set("Radial Dial");
        Assert.IsFalse(update.IsError == true, update.GetText());
        var target = ((UpdateRequest)_writes.Single()).Target;
        Assert.AreEqual(_rows[0].Id, target.Id);
        var json = JsonNode.Parse((string)target["metadatajson"])!;
        Assert.AreEqual(42, (int)json["other"]!);
        Assert.AreEqual("c3d4e5f6-a7b8-9012-cdef-345678901234", (string?)json["type"]);
        var clear = await Set("None");
        Assert.IsFalse(clear.IsError == true, clear.GetText());
        Assert.AreEqual(_rows[0].Id, _deleted.Single());
        Assert.AreEqual(0, _metadata.Updated.Count);
    }

    [TestMethod]
    [DataRow("integer", "LineChart", "None")]
    [DataRow("integer", "HeatMap", "Language")]
    [DataRow("integer", "RadialDial", "TimeZone")]
    [DataRow("string", "LineChart", "Email")]
    [DataRow("string", "StarRating", "Text")]
    [DataRow("memo", "LineChart", "RichText")]
    [DataRow("decimal", "StarRating", "")]
    [DataRow("money", "RadialDial", "")]
    [DataRow("datetime", "HeatMap", "")]
    [DataRow("boolean", "StarRating", "")]
    [DataRow("lookup", "RadialDial", "")]
    [DataRow("multipicklist", "HeatMap", "")]
    public async Task Create_MismatchFailsBeforeAnyWrite(string type, string renderer, string format)
    {
        var result = await Router().InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: new JsonObject { ["attribute_type"] = type, ["display_name"] = "New score",
                ["format"] = format, ["visualization"] = renderer, ["publish"] = false });
        Assert.IsTrue(result.IsError, result.GetText());
        StringAssert.Contains(result.GetText(), $"Visualization '{renderer}' is incompatible");
        Assert.AreEqual(0, _metadata.Created.Count + _metadata.Updated.Count + _writes.Count + _deleted.Count);
    }

    [TestMethod]
    [DataRow("update", false)]
    [DataRow("upsert", false)]
    [DataRow("upsert", true)]
    public async Task ExistingText_RejectsNumericRendererRegardlessOfDeclaredType(string action, bool dryRun)
    {
        SetColumn(TestMetadata.String("dev_score"));
        var result = await Router(dryRun).InvokeAsync(resource: "column", action: action, entity_name: "account", name: "dev_score",
            payload: new JsonObject { ["attribute_type"] = "integer", ["display_name"] = "Changed label",
                ["visualization"] = "HeatMap", ["publish"] = false });
        Assert.IsTrue(result.IsError, result.GetText());
        StringAssert.Contains(result.GetText(), "column type 'string'");
        Assert.AreEqual(0, _reads.Count + _writes.Count + _metadata.Updated.Count + _metadata.Created.Count);
    }

    [TestMethod]
    [DataRow("decimal", "RadialDial")]
    [DataRow("double", "HeatMap")]
    [DataRow("picklist", "HeatMap")]
    [DataRow("bigint", "StarRating")]
    [DataRow("memo", "LineChart")]
    public async Task Update_CompatibleRendererUsesExistingType(string type, string renderer)
    {
        SetColumn(type switch
        {
            "decimal" => TestMetadata.Decimal("dev_score"),
            "double" => TestMetadata.Double("dev_score"),
            "picklist" => TestMetadata.Picklist("dev_score", "Score", (10, "Low"), (90, "High")),
            "bigint" => TestMetadata.BigInt("dev_score"),
            "memo" => TestMetadata.Memo("dev_score"),
            _ => throw new ArgumentException(type)
        });
        var result = await Set(renderer);
        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writes.Count);
        Assert.AreEqual(0, _metadata.Updated.Count);
    }

    [TestMethod]
    public async Task Update_ChecksEffectiveFormatAndAllowsRepair()
    {
        var score = TestMetadata.Integer("dev_score");
        score.Format = IntegerFormat.Language;
        SetColumn(score);
        var invalid = await Set("HeatMap");
        Assert.IsTrue(invalid.IsError);
        StringAssert.Contains(invalid.GetText(), "Language");
        Assert.AreEqual(0, _reads.Count + _writes.Count);
        var result = await Router().InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_score",
            payload: new JsonObject { ["format"] = "None", ["visualization"] = "HeatMap", ["publish"] = false });
        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _metadata.Updated.Count);
        Assert.AreEqual(1, _writes.Count);
    }

    [TestMethod]
    public async Task Update_RejectsLineChartOnAutoNumber()
    {
        var serial = TestMetadata.String("dev_score");
        serial.AutoNumberFormat = "ID-{SEQNUM:4}";
        SetColumn(serial);
        var result = await Set("LineChart");
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "Visualization 'LineChart' is incompatible");
        Assert.AreEqual(0, _reads.Count + _writes.Count + _metadata.Updated.Count);
    }

    [TestMethod]
    public async Task Update_RejectsIncompatibleFormatInSameRequest()
    {
        var result = await Router().InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_score",
            payload: new JsonObject { ["format"] = "Duration", ["visualization"] = "StarRating", ["publish"] = false });
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "Duration");
        Assert.AreEqual(0, _reads.Count + _writes.Count + _metadata.Updated.Count);
    }

    [TestMethod]
    public async Task Clear_RemovesPreviouslyMismatchedRenderer()
    {
        SetColumn(TestMetadata.String("dev_score"));
        _rows.Add(Existing());
        var result = await Set("None");
        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(_rows[0].Id, _deleted.Single());
    }

    [TestMethod]
    public async Task InvalidOrAmbiguousRenderer_NeverWrites()
    {
        Assert.IsTrue((await Set("PieChart")).IsError);
        Assert.AreEqual(0, _reads.Count);
        _rows.Add(Existing("unknown"));
        Assert.IsTrue((await Set("None")).IsError);
        _rows[0] = Existing();
        _rows.Add(Existing());
        Assert.IsTrue((await Set("StarRating")).IsError);
        Assert.AreEqual(0, _writes.Count + _deleted.Count + _metadata.Updated.Count);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Create_UsesNewAttributeIdAndSolution(bool dryRun)
    {
        var result = await Router(dryRun).InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: new JsonObject { ["attribute_type"] = "integer", ["display_name"] = "Rating",
                ["visualization"] = "Star Rating", ["format"] = "None", ["max_value"] = 5d, ["publish"] = false });
        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual("StarRating", result.StructuredContent!.Value.GetProperty("extra").GetProperty("visualization").GetString());
        Assert.AreEqual(dryRun ? 0 : 1, _metadata.Created.Count);
        Assert.AreEqual(dryRun ? 0 : 1, _writes.Count);
        if (dryRun) return;
        var request = (CreateRequest)_writes.Single();
        Assert.AreEqual("DevKit", request["SolutionUniqueName"]);
        Assert.AreEqual(_metadata.Created.Single().MetadataId, ((EntityReference)request.Target["attribute"]).Id);
    }

    [TestMethod]
    public async Task OmittedVisualization_DoesNotRequireControlConfigurationAccess()
    {
        var result = await Router().InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_score",
            payload: new JsonObject { ["max_value"] = 31d, ["publish"] = false });
        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _metadata.Updated.Count);
        Assert.AreEqual(0, _reads.Count + _writes.Count + _deleted.Count);
    }

    [TestMethod]
    public async Task Create_RendererFailureReportsExistingColumn()
    {
        var execute = _fake.OnExecute!;
        _fake.OnExecute = r => r is CreateRequest ? throw new InvalidOperationException("Access denied") : execute(r);
        var result = await Router().InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: new JsonObject { ["attribute_type"] = "integer", ["display_name"] = "Rating",
                ["visualization"] = "StarRating", ["publish"] = false });
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "was created");
        Assert.AreEqual(1, _metadata.Created.Count);
    }

    [TestMethod]
    public async Task FullInspection_ResolvesRendererByAttributeId()
    {
        _rows.Add(Existing());
        var tool = new GetTablesTool(new MetadataService(_fake.Client)).WithOrgService(_fake.Client);
        var result = await tool.get_tables("account", filter: "dev_score", detail_level: "full");
        Assert.IsFalse(result.IsError == true, result.GetText());
        var entry = result.StructuredContent!.Value.GetProperty("table").GetProperty("attributes")[0];
        Assert.AreEqual("HeatMap", entry.GetProperty("visualization").GetString());
        Assert.AreEqual(1, _reads.Count);
    }
}
