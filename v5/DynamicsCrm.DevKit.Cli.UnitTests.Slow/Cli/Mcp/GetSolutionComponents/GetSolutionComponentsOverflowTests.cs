#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetSolutionComponents;

[TestClass, DoNotParallelize]
public sealed class GetSolutionComponentsOverflowTests
{
    private string _tempDir = null!;
    private string? _previousClientName;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-sc-overflow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _previousClientName = McpToolResults.ClientName;
        McpToolResults.ClientName = "antigravity";
    }

    [TestCleanup]
    public void Cleanup()
    {
        McpToolResults.ClientName = _previousClientName;
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [TestMethod]
    public void GetSolutionComponents_LargeLayerDeltaPayload_AutoSavesToMetadataFolderAndBoundsBothContentAndStructured()
    {
        var solId = Guid.NewGuid();
        var componentIds = Enumerable.Range(0, 25).Select(_ => Guid.NewGuid()).ToList();
        var activeIds = new HashSet<Guid>(componentIds.Take(3));
        var largeChangesJson = JsonSerializer.Serialize(new { diff = new string('X', 8_000) });
        var largeComponentJson = JsonSerializer.Serialize(new { payload = new string('Y', 8_000) });

        using var fake = CreateFakeClient(solId, "abiz_union_hub", componentIds, activeIds, largeChangesJson, largeComponentJson);
        var tool = new GetSolutionComponentsTool(fake.Client)
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "sol-managed"
        };

        var result = tool.get_solution_components(
            "abiz_union_hub",
            include_active_layers: true,
            include_layer_delta: true);

        Assert.IsFalse(result.IsError == true);
        var combinedBytes = McpResponseSizeGuard.MeasureCombinedPayloadBytes(result);
        Assert.IsTrue(
            combinedBytes <= McpResponseSizeGuard.DefaultMaxCombinedPayloadBytes,
            $"Combined payload ({combinedBytes} bytes) exceeded {McpResponseSizeGuard.DefaultMaxCombinedPayloadBytes} bytes.");

        var sc = result.StructuredContent!.Value;
        Assert.IsTrue(sc.GetProperty("truncated").GetBoolean());
        Assert.IsTrue(sc.GetProperty("componentsTruncated").GetBoolean());
        Assert.IsFalse(sc.TryGetProperty("components", out _), "Oversized overflow response must not include inline components array.");
        Assert.AreEqual(25, sc.GetProperty("totalComponents").GetInt32());
        Assert.AreEqual(3, sc.GetProperty("activeLayerCount").GetInt32());
        Assert.AreEqual(25, sc.GetProperty("countsByComponentType").GetProperty("60").GetInt32());
        Assert.AreEqual(3, sc.GetProperty("componentsWithActiveLayer").GetArrayLength());

        var firstActive = sc.GetProperty("componentsWithActiveLayer")[0];
        Assert.AreEqual(60, firstActive.GetProperty("componentType").GetInt32());
        Assert.IsFalse(string.IsNullOrWhiteSpace(firstActive.GetProperty("objectId").GetString()));
        Assert.IsFalse(string.IsNullOrWhiteSpace(firstActive.GetProperty("name").GetString()));

        var savedToFile = sc.GetProperty("savedToFile").GetString()!;
        Assert.IsFalse(string.IsNullOrWhiteSpace(savedToFile));
        Assert.IsTrue(File.Exists(savedToFile), $"Expected overflow file at '{savedToFile}'.");
        StringAssert.Contains(savedToFile, Path.Combine(".devkit", "sol-managed", "metadata"));
        StringAssert.Contains(Path.GetFileName(savedToFile), "solution_components_abiz_union_hub_");
        Assert.AreEqual(new FileInfo(savedToFile).Length, sc.GetProperty("fileSizeBytes").GetInt64());

        var hint = sc.GetProperty("hint").GetString()!;
        StringAssert.Contains(hint, savedToFile);
        StringAssert.Contains(hint, "rea_layer_delta");

        // Verify full file on disk is valid JSON with unwrapped objects and no \u0022 escaping
        var savedRawText = File.ReadAllText(savedToFile);
        Assert.IsFalse(savedRawText.Contains("\\u0022", StringComparison.Ordinal), "Saved JSON must not contain \\u0022 escaped quotes.");
        using var doc = JsonDocument.Parse(savedRawText);
        Assert.AreEqual(25, doc.RootElement.GetProperty("components").GetArrayLength());
        var savedFirst = doc.RootElement.GetProperty("components")[0];
        Assert.AreEqual(JsonValueKind.Object, savedFirst.GetProperty("targetLayerChanges").ValueKind);
        StringAssert.Contains(savedFirst.GetProperty("targetLayerChanges").GetProperty("diff").GetString(), "XXXX");
        Assert.AreEqual(JsonValueKind.Object, savedFirst.GetProperty("targetLayerComponentJson").ValueKind);
        StringAssert.Contains(savedFirst.GetProperty("targetLayerComponentJson").GetProperty("payload").GetString(), "YYYY");

        // Verify text content does not contain the inline huge delta payload
        var contentText = ((TextContentBlock)result.Content[0]).Text;
        Assert.IsFalse(contentText.Contains("XXXXXXXXXXXX", StringComparison.Ordinal));
        StringAssert.Contains(contentText, savedToFile);
    }

    [TestMethod]
    public void GetSolutionComponents_LargePayloadWithOutputPath_HonorsCustomPathAndCreatesDirectory()
    {
        var solId = Guid.NewGuid();
        var componentIds = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToList();
        var largeChangesJson = JsonSerializer.Serialize(new { diff = new string('Z', 10_000) });

        using var fake = CreateFakeClient(solId, "contoso_big", componentIds, new HashSet<Guid>(), largeChangesJson, null);
        var customPath = Path.Combine(_tempDir, ".solution-rea", "contoso_big", "01-inventory.json");

        var tool = new GetSolutionComponentsTool(fake.Client)
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "prod"
        };
        var result = tool.get_solution_components(
            "contoso_big",
            include_layer_delta: true,
            output_path: customPath);

        Assert.IsFalse(result.IsError == true);
        var combinedBytes = McpResponseSizeGuard.MeasureCombinedPayloadBytes(result);
        Assert.IsTrue(combinedBytes <= McpResponseSizeGuard.DefaultMaxCombinedPayloadBytes);

        var sc = result.StructuredContent!.Value;
        Assert.IsTrue(sc.GetProperty("truncated").GetBoolean());
        Assert.AreEqual(Path.GetFullPath(customPath), sc.GetProperty("savedToFile").GetString());
        Assert.IsTrue(File.Exists(customPath));

        using var doc = JsonDocument.Parse(File.ReadAllText(customPath));
        Assert.AreEqual(20, doc.RootElement.GetProperty("components").GetArrayLength());
    }

    [TestMethod]
    public void GetSolutionComponents_MoreThan50ActiveLayersOnOverflow_OmitsActiveLayerListAndKeepsCount()
    {
        var solId = Guid.NewGuid();
        var componentIds = Enumerable.Range(0, 60).Select(_ => Guid.NewGuid()).ToList();
        var activeIds = new HashSet<Guid>(componentIds);
        var largeChangesJson = JsonSerializer.Serialize(new { diff = new string('A', 4_000) });

        using var fake = CreateFakeClient(solId, "many_active", componentIds, activeIds, largeChangesJson, null);
        var tool = new GetSolutionComponentsTool(fake.Client)
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "dev"
        };

        var result = tool.get_solution_components("many_active", include_active_layers: true, include_layer_delta: true);

        Assert.IsFalse(result.IsError == true);
        Assert.IsTrue(McpResponseSizeGuard.MeasureCombinedPayloadBytes(result) <= McpResponseSizeGuard.DefaultMaxCombinedPayloadBytes);

        var sc = result.StructuredContent!.Value;
        Assert.IsTrue(sc.GetProperty("truncated").GetBoolean());
        Assert.AreEqual(60, sc.GetProperty("activeLayerCount").GetInt32());
        Assert.IsFalse(sc.TryGetProperty("componentsWithActiveLayer", out _), "Active layer list should be omitted when > 50 items.");
    }

    [TestMethod]
    public void GetSolutionComponents_SmallSolution_RemainsInlineWithoutOverflowFields()
    {
        var solId = Guid.NewGuid();
        var componentIds = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();

        using var fake = CreateFakeClient(solId, "small_sol", componentIds, new HashSet<Guid>(), "{\"ok\":true}", null);
        var tool = new GetSolutionComponentsTool(fake.Client)
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "dev"
        };

        var result = tool.get_solution_components("small_sol", include_layer_delta: true);

        Assert.IsFalse(result.IsError == true);
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual(3, sc.GetProperty("totalComponents").GetInt32());
        Assert.AreEqual(3, sc.GetProperty("components").GetArrayLength());
        Assert.IsFalse(sc.TryGetProperty("truncated", out _));
        Assert.IsFalse(sc.TryGetProperty("savedToFile", out _));
        Assert.IsFalse(sc.TryGetProperty("fileSizeBytes", out _));
    }

    [TestMethod]
    public async Task InspectMetadataFacade_AcceptsOutputPathOptionForSolutionComponents()
    {
        var solId = Guid.NewGuid();
        var componentIds = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        using var fake = CreateFakeClient(solId, "facade_sol", componentIds, new HashSet<Guid>(), null, null);
        var outputPath = Path.Combine(_tempDir, "nested", "inventory.json");

        using var bundle = new ConnectionBundle("dev", fake.Client, false, null, fake.Client, fake.Client, null!, null!, null!);
        var facade = new InspectMetadataTool(new SingleResolver(bundle));

        var result = await facade.InvokeAsync(
            resource: "solution_components",
            name: "facade_sol",
            options: new JsonObject { ["output_path"] = outputPath });

        Assert.IsFalse(result.IsError == true, ((TextContentBlock)result.Content[0]).Text);
        Assert.IsTrue(File.Exists(outputPath));
        Assert.AreEqual(Path.GetFullPath(outputPath), result.StructuredContent!.Value.GetProperty("savedToFile").GetString());
    }

    [TestMethod]
    public void GetSolutionComponents_IdenticalLayerChangesAndComponentJson_DeduplicatesComponentJson()
    {
        var solId = Guid.NewGuid();
        var componentIds = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToList();
        var sharedJson = JsonSerializer.Serialize(new { LogicalName = "Entity", Id = componentIds[0].ToString(), payload = new string('D', 10_000) });

        using var fake = CreateFakeClient(solId, "dedup_sol", componentIds, new HashSet<Guid>(), sharedJson, sharedJson);
        var outputPath = Path.Combine(_tempDir, ".solution-rea", "dedup_sol", "01-inventory.json");

        var tool = new GetSolutionComponentsTool(fake.Client)
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "dev"
        };
        var result = tool.get_solution_components("dedup_sol", include_layer_delta: true, output_path: outputPath);

        Assert.IsFalse(result.IsError == true);
        var raw = File.ReadAllText(outputPath);
        Assert.IsFalse(raw.Contains("\\u0022", StringComparison.Ordinal));
        using var doc = JsonDocument.Parse(raw);
        var first = doc.RootElement.GetProperty("components")[0];
        Assert.AreEqual(JsonValueKind.Object, first.GetProperty("targetLayerChanges").ValueKind);
        Assert.IsFalse(first.TryGetProperty("targetLayerComponentJson", out _), "Identical targetLayerComponentJson must be omitted.");
    }

    [TestMethod]
    public void McpResponseSizeGuard_SanitizesFileNameSegments()
    {
        Assert.AreEqual("my_sol_name", McpResponseSizeGuard.SanitizeFileNameSegment("my sol:name"));
        Assert.AreEqual("fallback", McpResponseSizeGuard.SanitizeFileNameSegment("   ", "fallback"));
    }

    private static FakeSdkClient CreateFakeClient(
        Guid solutionId,
        string solutionUniqueName,
        List<Guid> componentIds,
        HashSet<Guid> activeLayerIds,
        string? changesJson,
        string? componentJson)
    {
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                return new EntityCollection(
                [
                    new Entity("solution", solutionId)
                    {
                        ["uniquename"] = solutionUniqueName,
                        ["friendlyname"] = solutionUniqueName,
                        ["version"] = "1.0.0.0",
                        ["ismanaged"] = true
                    }
                ]);
            }

            if (qe.EntityName == "solutioncomponent")
            {
                return new EntityCollection(componentIds.Select(id => new Entity("solutioncomponent", Guid.NewGuid())
                {
                    ["componenttype"] = new OptionSetValue(60),
                    ["objectid"] = id
                }).ToList());
            }

            if (qe.EntityName == "systemform")
            {
                return new EntityCollection(componentIds.Select((id, idx) => new Entity("systemform", id)
                {
                    ["objecttypecode"] = "account",
                    ["name"] = $"Form {idx + 1}"
                }).ToList());
            }

            return new EntityCollection();
        };

        fake.OnExecute = req =>
        {
            if (req is ExecuteMultipleRequest bulk)
            {
                var resp = new ExecuteMultipleResponse();
                var items = new ExecuteMultipleResponseItemCollection();
                for (var i = 0; i < bulk.Requests.Count; i++)
                {
                    var rm = (RetrieveMultipleRequest)bulk.Requests[i];
                    var qe = (QueryExpression)rm.Query;
                    var idText = qe.Criteria.Conditions.First(c => c.AttributeName == "msdyn_componentid").Values[0]?.ToString() ?? "";
                    Guid.TryParse(idText, out var compId);

                    var layerEntities = new List<Entity>();
                    var targetLayer = new Entity("msdyn_componentlayer")
                    {
                        ["msdyn_order"] = 1,
                        ["msdyn_solutionname"] = solutionUniqueName
                    };
                    if (changesJson != null)
                        targetLayer["msdyn_changes"] = changesJson;
                    if (componentJson != null)
                        targetLayer["msdyn_componentjson"] = componentJson;
                    layerEntities.Add(targetLayer);

                    if (activeLayerIds.Contains(compId))
                    {
                        layerEntities.Add(new Entity("msdyn_componentlayer")
                        {
                            ["msdyn_order"] = 2,
                            ["msdyn_solutionname"] = "Active"
                        });
                    }

                    items.Add(new ExecuteMultipleResponseItem
                    {
                        RequestIndex = i,
                        Response = new RetrieveMultipleResponse
                        {
                            Results = { ["EntityCollection"] = new EntityCollection(layerEntities) }
                        }
                    });
                }
                resp.Results["Responses"] = items;
                return resp;
            }

            throw new InvalidOperationException($"Unexpected request: {req.GetType().Name}");
        };

        return fake;
    }

    private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
