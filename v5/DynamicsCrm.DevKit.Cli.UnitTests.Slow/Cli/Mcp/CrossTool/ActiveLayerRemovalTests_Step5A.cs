#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class ActiveLayerRemovalTests_Step5A
{
    private FakeSdkClient _fake = null!;
    private Guid _objectId;
    private List<Entity> _rows = null!;
    private List<QueryExpression> _queries = null!;
    private List<string> _writeCalls = null!;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _objectId = Guid.Parse("99999999-1111-2222-3333-444444444444");
        _rows = new List<Entity>();
        _queries = new List<QueryExpression>();
        _writeCalls = new List<string>();

        _fake.OnCreate = e => { _writeCalls.Add($"Create:{e.LogicalName}"); return Guid.NewGuid(); };
        _fake.OnUpdate = e => _writeCalls.Add($"Update:{e.LogicalName}");
        _fake.OnDelete = (name, id) => _writeCalls.Add($"Delete:{name}:{id}");
        _fake.OnExecute = req =>
        {
            _writeCalls.Add($"Execute:{req.RequestName}");
            throw new AssertFailedException($"component_layers inspection must NEVER call Execute ('{req.RequestName}').");
        };

        _fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            _queries.Add(qe);
            return new EntityCollection(_rows);
        };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    // ── L256.2: Default behavior unchanged (no msdyn_changes / msdyn_componentjson requested) ──

    [TestMethod]
    public void ComponentLayers_DefaultOptOut_PreservesLegacyOutputAndDoesNotQueryJsonColumns()
    {
        _rows.Add(new Entity("msdyn_componentlayer", Guid.NewGuid())
        {
            ["msdyn_order"] = 2,
            ["msdyn_solutionname"] = "Active",
            ["msdyn_changes"] = "{\"changed\":true}",
            ["msdyn_componentjson"] = "{\"id\":\"1\"}"
        });
        _rows.Add(new Entity("msdyn_componentlayer", Guid.NewGuid())
        {
            ["msdyn_order"] = 1,
            ["msdyn_solutionname"] = "ManagedBase"
        });

        var result = SolutionLayerInspector.Inspect(_fake.Client, 61, _objectId, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, _writeCalls.Count);
        var query = _queries.Single();
        Assert.IsFalse(query.ColumnSet.Columns.Contains("msdyn_changes"));
        Assert.IsFalse(query.ColumnSet.Columns.Contains("msdyn_componentjson"));

        var root = Structured(result);
        Assert.AreEqual(2, root.GetProperty("count").GetInt32());
        Assert.IsTrue(root.GetProperty("hasActiveLayer").GetBoolean());
        var active = root.GetProperty("layers")[0];
        Assert.AreEqual("Active", active.GetProperty("solutionName").GetString());
        Assert.IsFalse(active.TryGetProperty("changes", out _));
        Assert.IsFalse(active.TryGetProperty("componentJson", out _));
    }

    // ── L256.2: Active + Managed layers with valid msdyn_changes and msdyn_componentjson, 0 writes ──

    [TestMethod]
    public void ComponentLayers_OptInChangesAndComponentJson_ReadsBothLayersWithoutRemoveActiveLayer()
    {
        _rows.Add(new Entity("msdyn_componentlayer", Guid.NewGuid())
        {
            ["msdyn_order"] = 2,
            ["msdyn_solutionname"] = "Active",
            ["msdyn_changes"] = "{\"changedProperties\":[{\"name\":\"content\",\"old\":\"v1\",\"new\":\"v2\"}]}",
            ["msdyn_componentjson"] = "{\"webresourceid\":\"99999999-1111-2222-3333-444444444444\",\"name\":\"dev_/app.js\"}"
        });
        _rows.Add(new Entity("msdyn_componentlayer", Guid.NewGuid())
        {
            ["msdyn_order"] = 1,
            ["msdyn_solutionname"] = "ManagedBase",
            ["msdyn_changes"] = "[]",
            ["msdyn_componentjson"] = "{\"webresourceid\":\"99999999-1111-2222-3333-444444444444\",\"name\":\"dev_/app.js\",\"managed\":true}"
        });

        var result = SolutionLayerInspector.Inspect(
            _fake.Client,
            componentType: 61,
            objectId: _objectId,
            cancellationToken: CancellationToken.None,
            includeChanges: true,
            includeComponentJson: true,
            maxJsonChars: 8000);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, _writeCalls.Count, "Must NEVER call remove_active_layer or any write request.");

        var query = _queries.Single();
        CollectionAssert.Contains(query.ColumnSet.Columns.ToList(), "msdyn_changes");
        CollectionAssert.Contains(query.ColumnSet.Columns.ToList(), "msdyn_componentjson");

        var root = Structured(result);
        Assert.AreEqual(2, root.GetProperty("count").GetInt32());
        Assert.IsTrue(root.GetProperty("hasActiveLayer").GetBoolean());

        var activeLayer = root.GetProperty("layers")[0];
        Assert.AreEqual("Active", activeLayer.GetProperty("solutionName").GetString());
        Assert.IsTrue(activeLayer.GetProperty("isActiveLayer").GetBoolean());
        Assert.AreEqual("valid", activeLayer.GetProperty("changes").GetProperty("status").GetString());
        Assert.IsFalse(activeLayer.GetProperty("changes").GetProperty("truncated").GetBoolean());
        Assert.AreEqual("content", activeLayer.GetProperty("changes").GetProperty("json").GetProperty("changedProperties")[0].GetProperty("name").GetString());
        Assert.AreEqual("valid", activeLayer.GetProperty("componentJson").GetProperty("status").GetString());
        Assert.AreEqual("dev_/app.js", activeLayer.GetProperty("componentJson").GetProperty("json").GetProperty("name").GetString());

        var managedLayer = root.GetProperty("layers")[1];
        Assert.AreEqual("ManagedBase", managedLayer.GetProperty("solutionName").GetString());
        Assert.IsFalse(managedLayer.GetProperty("isActiveLayer").GetBoolean());
        Assert.AreEqual("valid", managedLayer.GetProperty("changes").GetProperty("status").GetString());
        Assert.AreEqual("valid", managedLayer.GetProperty("componentJson").GetProperty("status").GetString());
        Assert.IsTrue(managedLayer.GetProperty("componentJson").GetProperty("json").GetProperty("managed").GetBoolean());
    }

    // ── L256.2: All 5 statuses (missing, empty, valid, malformed, truncated) ──

    [TestMethod]
    public void ComponentLayers_DistinguishesAllFiveStatuses_MissingEmptyValidMalformedTruncated()
    {
        var largeValidJson = "{\"payload\":\"" + new string('A', 200) + "\"}";
        var malformedLong = "{broken_json:" + new string('X', 200);

        // Layer 5: missing (attribute not present) and null
        _rows.Add(new Entity("msdyn_componentlayer", Guid.NewGuid())
        {
            ["msdyn_order"] = 5,
            ["msdyn_solutionname"] = "Active",
            ["msdyn_componentjson"] = null
        });
        // Layer 4: empty string and whitespace
        _rows.Add(new Entity("msdyn_componentlayer", Guid.NewGuid())
        {
            ["msdyn_order"] = 4,
            ["msdyn_solutionname"] = "LayerEmpty",
            ["msdyn_changes"] = "",
            ["msdyn_componentjson"] = "   \t\r\n  "
        });
        // Layer 3: malformed JSON (exceeding maxJsonChars -> safe rawPreview truncated)
        _rows.Add(new Entity("msdyn_componentlayer", Guid.NewGuid())
        {
            ["msdyn_order"] = 3,
            ["msdyn_solutionname"] = "LayerMalformed",
            ["msdyn_changes"] = "{not valid json",
            ["msdyn_componentjson"] = malformedLong
        });
        // Layer 2: truncated valid JSON (exceeding maxJsonChars)
        _rows.Add(new Entity("msdyn_componentlayer", Guid.NewGuid())
        {
            ["msdyn_order"] = 2,
            ["msdyn_solutionname"] = "LayerTruncated",
            ["msdyn_changes"] = largeValidJson,
            ["msdyn_componentjson"] = "{\"ok\":true}"
        });

        var result = SolutionLayerInspector.Inspect(
            _fake.Client,
            componentType: 61,
            objectId: _objectId,
            cancellationToken: CancellationToken.None,
            includeChanges: true,
            includeComponentJson: true,
            maxJsonChars: 80);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, _writeCalls.Count);

        var layers = Structured(result).GetProperty("layers").EnumerateArray().ToList();

        // Missing
        Assert.AreEqual("missing", layers[0].GetProperty("changes").GetProperty("status").GetString());
        Assert.AreEqual("missing", layers[0].GetProperty("componentJson").GetProperty("status").GetString());

        // Empty
        Assert.AreEqual("empty", layers[1].GetProperty("changes").GetProperty("status").GetString());
        Assert.AreEqual("empty", layers[1].GetProperty("componentJson").GetProperty("status").GetString());

        // Malformed (short + long truncated)
        var malShort = layers[2].GetProperty("changes");
        Assert.AreEqual("malformed", malShort.GetProperty("status").GetString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(malShort.GetProperty("parseError").GetString()));
        Assert.IsFalse(malShort.GetProperty("truncated").GetBoolean());

        var malLong = layers[2].GetProperty("componentJson");
        Assert.AreEqual("malformed", malLong.GetProperty("status").GetString());
        Assert.IsTrue(malLong.GetProperty("truncated").GetBoolean());
        Assert.AreEqual(80, malLong.GetProperty("rawPreview").GetString()!.Length);
        Assert.AreEqual(malformedLong.Length, malLong.GetProperty("originalLength").GetInt32());

        // Truncated valid JSON + valid JSON
        var trunc = layers[3].GetProperty("changes");
        Assert.AreEqual("truncated", trunc.GetProperty("status").GetString());
        Assert.IsTrue(trunc.GetProperty("truncated").GetBoolean());
        Assert.AreEqual(largeValidJson.Length, trunc.GetProperty("originalLength").GetInt32());
        Assert.AreEqual(80, trunc.GetProperty("maxChars").GetInt32());
        Assert.AreEqual(80, trunc.GetProperty("content").GetString()!.Length);

        var valid = layers[3].GetProperty("componentJson");
        Assert.AreEqual("valid", valid.GetProperty("status").GetString());
        Assert.IsFalse(valid.GetProperty("truncated").GetBoolean());
        Assert.IsTrue(valid.GetProperty("json").GetProperty("ok").GetBoolean());
    }

    // ── L256.2: Sensitive field redaction ──

    [TestMethod]
    public void ComponentLayers_RedactsSensitiveFieldsInBothValidAndMalformedJson()
    {
        _rows.Add(new Entity("msdyn_componentlayer", Guid.NewGuid())
        {
            ["msdyn_order"] = 2,
            ["msdyn_solutionname"] = "Active",
            ["msdyn_changes"] = "{\"clientSecret\":\"MY_CLIENT_SECRET_123\",\"connectionString\":\"Server=db;Password=MY_DB_PASS;\",\"safeField\":\"hello\"}",
            ["msdyn_componentjson"] = "{\"apiKey\":\"MY_API_KEY_999\", broken"
        });

        var result = SolutionLayerInspector.Inspect(
            _fake.Client, 61, _objectId, CancellationToken.None,
            includeChanges: true, includeComponentJson: true, maxJsonChars: 8000);

        Assert.IsFalse(result.IsError == true, Text(result));
        var rawOutput = result.StructuredContent!.Value.GetRawText();

        Assert.IsFalse(rawOutput.Contains("MY_CLIENT_SECRET_123", StringComparison.Ordinal), rawOutput);
        Assert.IsFalse(rawOutput.Contains("MY_DB_PASS", StringComparison.Ordinal), rawOutput);
        Assert.IsFalse(rawOutput.Contains("MY_API_KEY_999", StringComparison.Ordinal), rawOutput);
        StringAssert.Contains(rawOutput, "[REDACTED]");
        StringAssert.Contains(rawOutput, "hello");
        Assert.AreEqual(0, _writeCalls.Count);
    }

    // ── L256.2: Access denied & validation errors handled cleanly ──

    [TestMethod]
    public void ComponentLayers_AccessDeniedAndInvalidMaxJsonChars_ReturnCleanErrorsWithZeroWrites()
    {
        _fake.OnRetrieveMultiple = _ => throw new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault
            {
                ErrorCode = unchecked((int)0x80040220),
                Message = "Principal user is missing prvReadmsdyn_componentlayer privilege."
            },
            new FaultReason("Access is denied."));

        var denied = SolutionLayerInspector.Inspect(
            _fake.Client, 61, _objectId, CancellationToken.None,
            includeChanges: true, includeComponentJson: true);

        Assert.IsTrue(denied.IsError == true);
        StringAssert.Contains(Text(denied), "Access denied");
        var details = Structured(denied).GetProperty("details");
        Assert.IsTrue(details.GetProperty("accessDenied").GetBoolean());

        // Invalid maxJsonChars
        var invalidMax = SolutionLayerInspector.Inspect(
            _fake.Client, 61, _objectId, CancellationToken.None,
            includeChanges: true, includeComponentJson: false, maxJsonChars: 0);
        Assert.IsTrue(invalidMax.IsError == true);
        StringAssert.Contains(Text(invalidMax), "max_json_chars");

        Assert.AreEqual(0, _writeCalls.Count);
    }
}
