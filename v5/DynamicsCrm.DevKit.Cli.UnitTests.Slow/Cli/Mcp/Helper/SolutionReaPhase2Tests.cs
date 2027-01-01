#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Helper;

[TestClass]
public sealed class SolutionReaPhase2Tests
{
    // ─────────────────────────────────────────────────────────────────────────
    // SolutionLayerDeltaHelper
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void FilterByTargetSolution_IsolatesTargetLayerFromStackedLayers()
    {
        var objectId = Guid.NewGuid();
        var rows = new[]
        {
            new Entity("msdyn_componentlayer")
            {
                ["msdyn_order"] = 1,
                ["msdyn_solutionname"] = "BaseSolution",
                ["msdyn_solutionversion"] = "1.0.0.0",
                ["msdyn_changes"] = "{\"base\":true}"
            },
            new Entity("msdyn_componentlayer")
            {
                ["msdyn_order"] = 2,
                ["msdyn_solutionname"] = "TargetManagedSol",
                ["msdyn_solutionversion"] = "2.3.0.0",
                ["msdyn_changes"] = "{\"targetField\":\"added\"}"
            },
            new Entity("msdyn_componentlayer")
            {
                ["msdyn_order"] = 3,
                ["msdyn_solutionname"] = "OtherIsvPatch",
                ["msdyn_solutionversion"] = "3.0.0.0",
                ["msdyn_changes"] = "{\"other\":true}"
            },
            new Entity("msdyn_componentlayer")
            {
                ["msdyn_order"] = 4,
                ["msdyn_solutionname"] = "Active",
                ["msdyn_changes"] = "{\"unmanaged\":true}"
            }
        };

        var delta = SolutionLayerDeltaHelper.FilterByTargetSolution(
            rows, "targetmanagedsol", componentType: 60, objectId, "SystemForm");

        Assert.IsTrue(delta.FoundInTargetSolution);
        Assert.AreEqual(2, delta.TargetLayerOrder);
        Assert.AreEqual("2.3.0.0", delta.TargetLayerVersion);
        Assert.IsTrue(delta.HasHigherStackedLayers);
        Assert.IsTrue(delta.HasActiveLayer);
        Assert.AreEqual("{\"targetField\":\"added\"}", delta.ChangesJson);
        CollectionAssert.AreEqual(
            new[] { "BaseSolution", "OtherIsvPatch", "Active" },
            delta.OtherSolutionLayers);
    }

    [TestMethod]
    public void FilterByTargetSolution_TopMostTargetLayer_HasHigherStackedLayersFalse()
    {
        var objectId = Guid.NewGuid();
        var rows = new[]
        {
            new Entity("msdyn_componentlayer")
            {
                ["msdyn_order"] = 1,
                ["msdyn_solutionname"] = "System"
            },
            new Entity("msdyn_componentlayer")
            {
                ["msdyn_order"] = 2,
                ["msdyn_solutionname"] = "MyManagedApp",
                ["msdyn_changes"] = "{\"clean\":true}"
            }
        };

        var delta = SolutionLayerDeltaHelper.FilterByTargetSolution(
            rows, "MyManagedApp", componentType: 29, objectId, "Workflow");

        Assert.IsTrue(delta.FoundInTargetSolution);
        Assert.AreEqual(2, delta.TargetLayerOrder);
        Assert.IsFalse(delta.HasHigherStackedLayers);
        Assert.IsFalse(delta.HasActiveLayer);
        CollectionAssert.AreEqual(new[] { "System" }, delta.OtherSolutionLayers);
    }

    [TestMethod]
    public void ExtractTargetLayer_QueriesMsdynComponentLayerAndIsolatesTarget()
    {
        var formId = Guid.NewGuid();
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            Assert.IsInstanceOfType<QueryExpression>(query);
            var qe = (QueryExpression)query;
            Assert.AreEqual("msdyn_componentlayer", qe.EntityName);
            return new EntityCollection(
            [
                new Entity("msdyn_componentlayer")
                {
                    ["msdyn_order"] = 1,
                    ["msdyn_solutionname"] = "TargetSol",
                    ["msdyn_changes"] = "{\"formxml\":\"<form/>\"}"
                }
            ]);
        };

        var delta = SolutionLayerDeltaHelper.ExtractTargetLayer(
            fake.Client, "TargetSol", componentType: 60, formId);

        Assert.IsTrue(delta.FoundInTargetSolution);
        Assert.AreEqual(1, delta.TargetLayerOrder);
        Assert.AreEqual("{\"formxml\":\"<form/>\"}", delta.ChangesJson);
        Assert.IsFalse(delta.HasHigherStackedLayers);
    }

    [TestMethod]
    public void FilterByTargetSolution_IdenticalComponentJson_IsDeduplicated()
    {
        var objectId = Guid.NewGuid();
        const string sharedJson = "{\"LogicalName\":\"Entity\",\"Attributes\":[]}";
        var rows = new[]
        {
            new Entity("msdyn_componentlayer")
            {
                ["msdyn_order"] = 1,
                ["msdyn_solutionname"] = "TargetSol",
                ["msdyn_changes"] = sharedJson,
                ["msdyn_componentjson"] = sharedJson
            }
        };

        var delta = SolutionLayerDeltaHelper.FilterByTargetSolution(
            rows, "TargetSol", componentType: 1, objectId, "Entity");

        Assert.AreEqual(sharedJson, delta.ChangesJson);
        Assert.IsNull(delta.ComponentJson);
    }

    [TestMethod]
    public async Task ReaLayerDelta_OversizedPayload_AutoSavesUnwrappedJsonAndBoundsResponse()
    {
        var formId = Guid.NewGuid();
        var largeChanges = JsonSerializer.Serialize(new { LogicalName = "SystemForm", formxml = new string('F', 140_000) });
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit-rea-delta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var outputPath = Path.Combine(tempDir, "delta.json");
        var previousClient = McpToolResults.ClientName;
        McpToolResults.ClientName = "antigravity";

        try
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = _ => new EntityCollection(
            [
                new Entity("msdyn_componentlayer")
                {
                    ["msdyn_order"] = 1,
                    ["msdyn_solutionname"] = "TargetSol",
                    ["msdyn_changes"] = largeChanges,
                    ["msdyn_componentjson"] = largeChanges
                }
            ]);

            using var bundle = new DynamicsCrm.DevKit.Cli.Mcp.ConnectionBundle("dev", fake.Client, false, null, fake.Client, fake.Client, null!, null!, null!);
            var result = await DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging.SolutionReaOperations.RunAsync(
                new SingleResolver(bundle),
                "rea_layer_delta",
                target: formId.ToString("D"),
                solutionName: "TargetSol",
                payload: DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing.McpPayload.From(new System.Text.Json.Nodes.JsonObject
                {
                    ["source_env"] = "dev",
                    ["component_type"] = 60,
                    ["include_changes"] = true,
                    ["include_component_json"] = true,
                    ["output_path"] = outputPath
                }),
                defaultEnv: "dev",
                askUser: null,
                resolveWorkspace: null,
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(result.IsError == true);
            Assert.IsTrue(McpResponseSizeGuard.MeasureCombinedPayloadBytes(result) <= McpResponseSizeGuard.DefaultMaxCombinedPayloadBytes);
            var sc = result.StructuredContent!.Value;
            Assert.IsTrue(sc.GetProperty("truncated").GetBoolean());
            Assert.AreEqual(Path.GetFullPath(outputPath), sc.GetProperty("savedToFile").GetString());
            Assert.IsFalse(sc.TryGetProperty("changesJson", out _));
            Assert.IsFalse(sc.TryGetProperty("componentJson", out _));

            var raw = File.ReadAllText(outputPath);
            Assert.IsFalse(raw.Contains("\\u0022", StringComparison.Ordinal));
            using var doc = JsonDocument.Parse(raw);
            Assert.AreEqual(JsonValueKind.Object, doc.RootElement.GetProperty("ChangesJson").ValueKind);
            Assert.IsFalse(doc.RootElement.TryGetProperty("ComponentJson", out _));
        }
        finally
        {
            McpToolResults.ClientName = previousClient;
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void GetSolutionComponents_IncludeLayerDelta_EnrichesEntriesWithStackedLayerMetadata()
    {
        var solId = Guid.NewGuid();
        var wfId = Guid.NewGuid();
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                return new EntityCollection(
                [
                    new Entity("solution", solId)
                    {
                        ["uniquename"] = "ContosoManaged",
                        ["friendlyname"] = "Contoso Managed",
                        ["version"] = "1.2.0.0",
                        ["ismanaged"] = true
                    }
                ]);
            }

            if (qe.EntityName == "solutioncomponent")
            {
                return new EntityCollection(
                [
                    new Entity("solutioncomponent", Guid.NewGuid())
                    {
                        ["componenttype"] = new OptionSetValue(29),
                        ["objectid"] = wfId
                    }
                ]);
            }

            if (qe.EntityName == "workflow")
            {
                return new EntityCollection(
                [
                    new Entity("workflow", wfId) { ["name"] = "Contoso Auto-Notify" }
                ]);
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
                    var idCond = qe.Criteria.Conditions.First(c => c.AttributeName == "msdyn_componentid");
                    Assert.IsInstanceOfType<string>(idCond.Values[0], "msdyn_componentid filter must use String 'D' format.");
                    Assert.IsFalse(qe.ColumnSet.Columns.Contains("msdyn_solutionversion"), "Must not select undocumented msdyn_solutionversion.");
                    Assert.IsTrue(qe.ColumnSet.Columns.Contains("msdyn_changes"));

                    var layerCollection = new EntityCollection(
                    [
                        new Entity("msdyn_componentlayer")
                        {
                            ["msdyn_order"] = 1,
                            ["msdyn_solutionname"] = "ContosoManaged",
                            ["msdyn_changes"] = "{\"ChangedProperties\":[\"formxml\"]}"
                        },
                        new Entity("msdyn_componentlayer")
                        {
                            ["msdyn_order"] = 2,
                            ["msdyn_solutionname"] = "Active"
                        }
                    ]);
                    items.Add(new ExecuteMultipleResponseItem
                    {
                        RequestIndex = i,
                        Response = new RetrieveMultipleResponse
                        {
                            Results = { ["EntityCollection"] = layerCollection }
                        }
                    });
                }
                resp.Results["Responses"] = items;
                return resp;
            }

            throw new InvalidOperationException($"Unexpected request: {req.GetType().Name}");
        };

        var tool = new GetSolutionComponentsTool(fake.Client);

        // With include_layer_delta = true
        var result = tool.get_solution_components("ContosoManaged", include_active_layers: true, include_layer_delta: true);
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var comp = result.StructuredContent!.Value.GetProperty("components")[0];
        Assert.AreEqual(1, comp.GetProperty("targetLayerOrder").GetInt32());
        Assert.IsTrue(comp.GetProperty("hasHigherStackedLayers").GetBoolean());
        Assert.IsTrue(comp.GetProperty("hasActiveLayer").GetBoolean());
        Assert.AreEqual("Active", comp.GetProperty("otherSolutionLayers")[0].GetString());
        StringAssert.Contains(comp.GetProperty("targetLayerChanges").GetString(), "formxml");

        // Through public InspectMetadataTool MCP facade
        using var bundle = new DynamicsCrm.DevKit.Cli.Mcp.ConnectionBundle("sandbox", fake.Client, false, null, fake.Client, fake.Client, null!, null!, null!);
        var facade = new InspectMetadataTool(new SingleResolver(bundle));
        var facadeResult = facade.InvokeAsync(
            resource: "solution_components",
            name: "ContosoManaged",
            options: new System.Text.Json.Nodes.JsonObject { ["include_layer_delta"] = true }).GetAwaiter().GetResult();
        Assert.IsFalse(facadeResult.IsError == true, facadeResult.StructuredContent?.GetRawText());
        var facadeComp = facadeResult.StructuredContent!.Value.GetProperty("components")[0];
        Assert.AreEqual(1, facadeComp.GetProperty("targetLayerOrder").GetInt32());
        StringAssert.Contains(facadeComp.GetProperty("targetLayerChanges").GetString(), "formxml");

        // With include_layer_delta = false (default) — backward-compatible omission
        var defaultResult = tool.get_solution_components("ContosoManaged");
        Assert.IsFalse(defaultResult.IsError == true);
        var defaultComp = defaultResult.StructuredContent!.Value.GetProperty("components")[0];
        Assert.IsFalse(defaultComp.TryGetProperty("targetLayerOrder", out _));
        Assert.IsFalse(defaultComp.TryGetProperty("hasHigherStackedLayers", out _));
        Assert.IsFalse(defaultComp.TryGetProperty("otherSolutionLayers", out _));
        Assert.IsFalse(defaultComp.TryGetProperty("targetLayerChanges", out _));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GuidPreservationHelper & IdMapStore
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void SupportsExplicitId_DistinguishesSupportedCustomAndPlatformGeneratedEntities()
    {
        Assert.IsTrue(GuidPreservationHelper.SupportsExplicitId("systemform"));
        Assert.IsTrue(GuidPreservationHelper.SupportsExplicitId("savedquery"));
        Assert.IsTrue(GuidPreservationHelper.SupportsExplicitId("workflow"));
        Assert.IsTrue(GuidPreservationHelper.SupportsExplicitId("webresource"));
        Assert.IsTrue(GuidPreservationHelper.SupportsExplicitId("role"));
        Assert.IsTrue(GuidPreservationHelper.SupportsExplicitId("abc_configuration"));

        Assert.IsFalse(GuidPreservationHelper.SupportsExplicitId("canvasapp"));
        Assert.IsFalse(GuidPreservationHelper.SupportsExplicitId("plugintype"));
        Assert.IsFalse(GuidPreservationHelper.SupportsExplicitId("sdkmessageprocessingstep"));
        Assert.IsFalse(GuidPreservationHelper.SupportsExplicitId("pluginpackage"));
        Assert.IsFalse(GuidPreservationHelper.SupportsExplicitId(""));
    }

    [TestMethod]
    public void ResolveCreateId_PreservesWhenTargetDoesNotExist()
    {
        var sourceId = Guid.NewGuid();
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => throw new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220969, Message = $"savedquery With Id = {id:D} Does Not Exist" },
            new FaultReason("Does Not Exist"));

        var entity = new Entity("savedquery") { ["name"] = "My View" };
        var decision = GuidPreservationHelper.ApplyCreateId(fake.Client, entity, sourceId);

        Assert.IsTrue(decision.Preserve);
        Assert.AreEqual(sourceId, decision.AssignedId);
        Assert.AreEqual("preserved", decision.Reason);
        Assert.AreEqual(sourceId, entity.Id);
    }

    [TestMethod]
    public void ResolveCreateId_FallsBackSafelyOnCollisionAndRecordsMapping()
    {
        var sourceId = Guid.NewGuid();
        var freshTargetId = Guid.NewGuid();
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) => new Entity(entityName, id);

        var entity = new Entity("systemform") { ["name"] = "Account Main" };
        var decision = GuidPreservationHelper.ApplyCreateId(fake.Client, entity, sourceId);

        Assert.IsFalse(decision.Preserve);
        Assert.IsNull(decision.AssignedId);
        Assert.AreEqual("target_id_collision", decision.Reason);
        Assert.AreEqual(Guid.Empty, entity.Id);

        var idMap = new IdMapStore();
        Assert.IsTrue(GuidPreservationHelper.RecordIfChanged(idMap, sourceId, freshTargetId, "systemform", "account"));
        Assert.IsTrue(idMap.TryResolve(sourceId, out var resolved));
        Assert.AreEqual(freshTargetId, resolved);
    }

    [TestMethod]
    public void ResolveCreateId_PlatformGeneratedEntity_SkipsProbeAndFallsBack()
    {
        var sourceId = Guid.NewGuid();
        var retrieveCalled = false;
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, _, _) =>
        {
            retrieveCalled = true;
            return new Entity("canvasapp", sourceId);
        };

        var decision = GuidPreservationHelper.ResolveCreateId(fake.Client, "canvasapp", sourceId);

        Assert.IsFalse(retrieveCalled);
        Assert.IsFalse(decision.Preserve);
        Assert.AreEqual("platform_generated_id", decision.Reason);
    }

    [TestMethod]
    public void IdMapStore_SaveLoadAndRewriteGuidsInText_RoundTripsCleanly()
    {
        var oldViewId = Guid.NewGuid();
        var newViewId = Guid.NewGuid();
        var untouchedId = Guid.NewGuid();

        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_idmap_test_" + Guid.NewGuid().ToString("N"));
        var mapPath = Path.Combine(tempDir, "id-map.json");
        try
        {
            var store = new IdMapStore();
            store.Record(oldViewId, newViewId, "savedquery", "account");
            store.SaveToFile(mapPath);

            var loaded = IdMapStore.LoadFromFile(mapPath);
            Assert.AreEqual(1, loaded.Count);
            Assert.IsTrue(loaded.TryResolve(oldViewId, out var resolved));
            Assert.AreEqual(newViewId, resolved);

            // Verify canonical schema v2 JSON format
            using var doc = JsonDocument.Parse(File.ReadAllText(mapPath));
            Assert.AreEqual(IdMapStore.CurrentSchemaVersion, doc.RootElement.GetProperty("schemaVersion").GetInt32());
            var entries = doc.RootElement.GetProperty("entries");
            Assert.AreEqual(1, entries.GetArrayLength());
            var entry = entries[0];
            Assert.AreEqual(oldViewId.ToString("D").ToLowerInvariant(), entry.GetProperty("oldGuid").GetString());
            Assert.AreEqual(newViewId.ToString("D").ToLowerInvariant(), entry.GetProperty("newGuid").GetString());
            Assert.AreEqual("savedquery", entry.GetProperty("componentType").GetString());
            Assert.AreEqual("account", entry.GetProperty("logicalName").GetString());

            // Case-insensitive GUID rewrite leaves unmapped GUIDs untouched
            var formXml = $"<ViewId>{oldViewId.ToString("D").ToUpperInvariant()}</ViewId><Other>{untouchedId:D}</Other>";
            var rewritten = loaded.RewriteGuidsInText(formXml, out var count);
            Assert.AreEqual(1, count);
            StringAssert.Contains(rewritten, newViewId.ToString("D").ToLowerInvariant());
            StringAssert.Contains(rewritten, untouchedId.ToString("D"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void IdMapStore_R4_01_PersistsTableScopedEntriesAcrossSaveLoad_HandlesReverseOrder_LegacyV1_Ambiguity_And_CorruptSchema()
    {
        var sharedOldId = Guid.NewGuid();
        var queueNewId = Guid.NewGuid();
        var slaNewId = Guid.NewGuid();
        var uniqueOldId = Guid.NewGuid();
        var uniqueNewId = Guid.NewGuid();

        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_idmap_r401_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Forward order: queue then sla with SAME oldGuid, DIFFERENT newGuid -> Save -> Load
            var mapForward = Path.Combine(tempDir, "forward.json");
            var store1 = new IdMapStore();
            store1.Record(sharedOldId, queueNewId, "queue", "SupportQueue");
            store1.Record(sharedOldId, slaNewId, "sla", "GoldSLA");
            store1.Record(uniqueOldId, uniqueNewId, "template", "WelcomeEmail");
            Assert.AreEqual(3, store1.Count);
            store1.SaveToFile(mapForward);

            var loaded1 = IdMapStore.LoadFromFileStrict(mapForward);
            Assert.AreEqual(3, loaded1.Count);
            Assert.IsTrue(loaded1.TryResolveForTable("queue", sharedOldId, out var rQueue1));
            Assert.AreEqual(queueNewId, rQueue1);
            Assert.IsTrue(loaded1.TryResolveForTable("sla", sharedOldId, out var rSla1));
            Assert.AreEqual(slaNewId, rSla1);
            Assert.IsTrue(loaded1.TryResolveForTable("template", uniqueOldId, out var rTpl1));
            Assert.AreEqual(uniqueNewId, rTpl1);

            // 2. Reverse insertion order: sla then queue -> Save -> Load -> both still intact
            var mapReverse = Path.Combine(tempDir, "reverse.json");
            var store2 = new IdMapStore();
            store2.Record(sharedOldId, slaNewId, "sla", "GoldSLA");
            store2.Record(sharedOldId, queueNewId, "queue", "SupportQueue");
            store2.SaveToFile(mapReverse);

            var loaded2 = IdMapStore.LoadFromFileStrict(mapReverse);
            Assert.AreEqual(2, loaded2.Count);
            Assert.IsTrue(loaded2.TryResolveForTable("queue", sharedOldId, out var rQueue2));
            Assert.AreEqual(queueNewId, rQueue2);
            Assert.IsTrue(loaded2.TryResolveForTable("sla", sharedOldId, out var rSla2));
            Assert.AreEqual(slaNewId, rSla2);

            // 3. Ambiguous generic resolution & RewriteGuidsInText MUST NOT arbitrarily pick one table's GUID
            Assert.IsTrue(loaded1.IsAmbiguous(sharedOldId));
            Assert.IsFalse(loaded1.TryResolve(sharedOldId, out _), "Ambiguous oldGuid without table context must return false.");
            Assert.IsFalse(loaded1.Entries.ContainsKey(sharedOldId.ToString("D")));
            Assert.IsTrue(loaded1.TryResolve(uniqueOldId, out var rUnique));
            Assert.AreEqual(uniqueNewId, rUnique);

            var text = $"ambig={sharedOldId:D};unique={uniqueOldId:D}";
            var rewritten = loaded1.RewriteGuidsInText(text, out var replaced);
            Assert.AreEqual(1, replaced, "Only unambiguous GUID may be rewritten in text.");
            StringAssert.Contains(rewritten, $"ambig={sharedOldId:D}");
            StringAssert.Contains(rewritten, $"unique={uniqueNewId:D}");

            // 4. Legacy v1 format compatibility
            var legacyPath = Path.Combine(tempDir, "legacy-v1.json");
            File.WriteAllText(legacyPath, $$"""
                {
                  "{{uniqueOldId:D}}": { "newGuid": "{{uniqueNewId:D}}", "componentType": "queue", "logicalName": "LegacyQ" }
                }
                """);
            var loadedLegacy = IdMapStore.LoadFromFileStrict(legacyPath);
            Assert.AreEqual(1, loadedLegacy.Count);
            Assert.IsTrue(loadedLegacy.TryResolveForTable("queue", uniqueOldId, out var rLegacy));
            Assert.AreEqual(uniqueNewId, rLegacy);

            // 5. Corrupted JSON, empty file, unsupported schemaVersion, malformed entry -> throw
            var corruptPath = Path.Combine(tempDir, "corrupt.json");
            File.WriteAllText(corruptPath, "{ not valid json");
            Assert.Throws<JsonException>(() => IdMapStore.LoadFromFile(corruptPath));

            var emptyPath = Path.Combine(tempDir, "empty.json");
            File.WriteAllText(emptyPath, "   ");
            Assert.Throws<InvalidDataException>(() => IdMapStore.LoadFromFileStrict(emptyPath));

            Assert.Throws<InvalidDataException>(() => IdMapStore.ParseJson("{\"schemaVersion\":99,\"entries\":[]}"));
            Assert.Throws<InvalidDataException>(() => IdMapStore.ParseJson("{\"schemaVersion\":2,\"entries\":[{\"oldGuid\":\"not-a-guid\",\"newGuid\":\"11111111-1111-1111-1111-111111111111\",\"componentType\":\"queue\"}]}"));
            Assert.Throws<InvalidDataException>(() => IdMapStore.ParseJson("[]"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class SingleResolver(DynamicsCrm.DevKit.Cli.Mcp.ConnectionBundle connection) : DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<DynamicsCrm.DevKit.Cli.Mcp.ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<DynamicsCrm.DevKit.Cli.Mcp.ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
