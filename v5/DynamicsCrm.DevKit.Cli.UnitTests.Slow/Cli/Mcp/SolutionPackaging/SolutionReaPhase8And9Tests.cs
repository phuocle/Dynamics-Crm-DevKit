#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
using DynamicsCrm.DevKit.Cli.Mcp.Resources;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Plugin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.ServiceModel;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.SolutionPackaging;

[TestClass]
public sealed class SolutionReaPhase8And9Tests
{
    [TestMethod]
    public void PluginReversePipeline_AllowedStepIds_ExcludesStepsOutsideTargetSolution()
    {
        var assemblyId = Guid.NewGuid();
        var pluginTypeId = Guid.NewGuid();
        var includedStepId = Guid.NewGuid();
        var otherSolStepId = Guid.NewGuid();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("pluginassembly", id)
        {
            ["name"] = "Shared.Plugins",
            ["sourcetype"] = new OptionSetValue(0),
            ["isolationmode"] = new OptionSetValue(2),
            ["content"] = Convert.ToBase64String(new byte[] { 0x4D, 0x5A })
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "plugintype")
            {
                return new EntityCollection(
                [
                    new Entity("plugintype", pluginTypeId) { ["typename"] = "Shared.Plugins.OnUpdate", ["isworkflowactivity"] = false }
                ]);
            }
            if (qe.EntityName == "sdkmessageprocessingstep")
            {
                return new EntityCollection(
                [
                    new Entity("sdkmessageprocessingstep", includedStepId)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", pluginTypeId),
                        ["name"] = "IncludedStep",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Update"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                    },
                    new Entity("sdkmessageprocessingstep", otherSolStepId)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", pluginTypeId),
                        ["name"] = "OtherSolutionStep",
                        ["stage"] = new OptionSetValue(20),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Delete"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "contact")
                    }
                ]);
            }
            return new EntityCollection();
        };

        var allowed = new HashSet<Guid> { includedStepId };
        var extracted = PluginReversePipeline.ExtractAssembly(fake.Client, assemblyId, allowedStepIds: allowed);

        Assert.HasCount(1, extracted.Types);
        Assert.HasCount(1, extracted.Types[0].Steps);
        Assert.AreEqual(includedStepId, extracted.Types[0].Steps[0].StepId);
        Assert.AreEqual("IncludedStep", extracted.Types[0].Steps[0].Name);
    }

    [TestMethod]
    public async Task EnterpriseConfigReplayHelper_CustomConnector_DeploysViaMiniZipAndAutoDeletesTempSolution()
    {
        var connectorId = Guid.NewGuid();
        var tempSolId = Guid.NewGuid();
        var importedConnectorId = Guid.NewGuid();
        string? capturedTempName = null;
        var tempExists = true;
        var deletedIds = new List<Guid>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("connector", entityName);
            return new Entity("connector", connectorId)
            {
                ["name"] = "con_erp",
                ["displayname"] = "Contoso ERP",
                ["openapidefinition"] = "{\"swagger\":\"2.0\"}",
                ["connectionparameters"] = "{}",
                ["policytemplateinstances"] = "[]",
                ["ismanaged"] = true
            };
        };

        fake.OnExecute = req =>
        {
            if (req is ImportSolutionRequest importReq)
            {
                using var archive = new ZipArchive(new MemoryStream(importReq.CustomizationFile), ZipArchiveMode.Read);
                using var solStream = archive.GetEntry("solution.xml")!.Open();
                capturedTempName = XDocument.Load(solStream).Descendants("UniqueName").First().Value;
                Assert.IsNotNull(archive.GetEntry("Connectors/con_erp_openapidefinition.json"));
                return new ImportSolutionResponse();
            }
            if (req is AddSolutionComponentRequest)
                return new AddSolutionComponentResponse();
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                var requestedName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString();
                if (string.Equals(requestedName, "ContosoUnmanaged", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
                if (!tempExists || string.IsNullOrWhiteSpace(capturedTempName))
                    return new EntityCollection();
                return new EntityCollection([new Entity("solution", tempSolId) { ["uniquename"] = capturedTempName, ["ismanaged"] = false }]);
            }
            if (qe.EntityName == "solutioncomponent")
            {
                return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(372), ["objectid"] = importedConnectorId }]);
            }
            return new EntityCollection();
        };

        fake.OnDelete = (entityName, id) =>
        {
            if (entityName == "solution" && id == tempSolId)
            {
                deletedIds.Add(id);
                tempExists = false;
            }
        };

        var extracted = EnterpriseConfigReplayHelper.ExtractCustomConnector(fake.Client, connectorId);
        Assert.AreEqual("con_erp", extracted.Name);

        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var publisher = new MiniSolutionPublisher("contoso", "Contoso", "con", 10000);
        var result = await EnterpriseConfigReplayHelper.DeployCustomConnectorAsync(
            ctx, fake.Client, extracted, publisher, "ContosoUnmanaged");

        Assert.IsTrue(result.Success, result.ImportResult.ErrorMessage);
        Assert.IsTrue(result.ImportResult.TempSolutionDeleted);
        CollectionAssert.AreEqual(new[] { tempSolId }, deletedIds);
        Assert.IsTrue(result.PostDeployChecklist.Any(c => c.Contains("OAuth 2.0 Client Secret")));
    }

    [TestMethod]
    public void EnterpriseConfigReplayHelper_ReplayTableRecords_PreservesGuidsRemapsLookupsAndActivates()
    {
        var sourceId = Guid.NewGuid();
        var oldQueueId = Guid.NewGuid();
        var newQueueId = Guid.NewGuid();

        var idMap = new IdMapStore();
        idMap.Record(oldQueueId, newQueueId, "queue", "Support Queue");

        Entity? createdRecord = null;
        var activatedCount = 0;

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => throw new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220969, Message = $"Does Not Exist: {id:D}" },
            new FaultReason("Does Not Exist"));
        fake.OnCreate = e =>
        {
            createdRecord = e;
            return e.Id == Guid.Empty ? Guid.NewGuid() : e.Id;
        };
        fake.OnExecute = req =>
        {
            if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer)
                return BuildMetadataResponse(rer.LogicalName);
            if (req is SetStateRequest)
            {
                activatedCount++;
                return new SetStateResponse();
            }
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        var sourceRecord = new Entity("con_config", sourceId)
        {
            ["con_configid"] = sourceId,
            ["con_name"] = "Default Config",
            ["con_queueid"] = new EntityReference("queue", oldQueueId),
            ["createdon"] = DateTime.UtcNow,
            ["versionnumber"] = 123L
        };

        var ctx = new McpExecutionContext(false);
        var replay = EnterpriseConfigReplayHelper.ReplayTableRecords(
            ctx, fake.Client, "con_config", [sourceRecord], idMap, activateAfterCreate: true);

        Assert.AreEqual(1, replay.CreatedCount);
        Assert.AreEqual(1, replay.PreservedGuidCount);
        Assert.AreEqual(0, replay.RemappedGuidCount);
        Assert.AreEqual(1, replay.ActivatedCount);
        Assert.AreEqual(1, activatedCount);
        Assert.IsNotNull(createdRecord);
        Assert.AreEqual(sourceId, createdRecord!.Id);
        Assert.IsFalse(createdRecord.Contains("createdon"));
        Assert.IsFalse(createdRecord.Contains("versionnumber"));
        Assert.AreEqual(newQueueId, createdRecord.GetAttributeValue<EntityReference>("con_queueid")?.Id);
    }

    [TestMethod]
    public void DevKitPrompts_SolutionRea_IsRegisteredWithTypedAliasParametersAndFastFailGate()
    {
        var method = typeof(DevKitPrompts).GetMethod(nameof(DevKitPrompts.SolutionRea), BindingFlags.Public | BindingFlags.Static);
        Assert.IsNotNull(method);

        var promptAttr = method!.GetCustomAttribute<McpServerPromptAttribute>();
        Assert.IsNotNull(promptAttr);
        Assert.AreEqual("solution_rea", promptAttr!.Name);

        var parameters = method.GetParameters().Select(p => p.Name).ToArray();
        CollectionAssert.AreEqual(
            new[] { "source_env", "target_env", "solution_name", "target_solution_name", "decompile_pcf", "include_seed_data" },
            parameters);

        var promptText = DevKitPrompts.SolutionRea("PROD", "DEV2", "ContosoManaged", "ContosoUnmanaged", decompile_pcf: "true", include_seed_data: "con_config");
        StringAssert.Contains(promptText, "docs://solution_rea_guide");
        StringAssert.Contains(promptText, "get_context(action='connections')");
        StringAssert.Contains(promptText, "rea_preflight");
        StringAssert.Contains(promptText, "ismanaged=true");
        StringAssert.Contains(promptText, "ContosoManaged");
        StringAssert.Contains(promptText, "ContosoUnmanaged");
        StringAssert.Contains(promptText, "con_config");
        StringAssert.Contains(promptText, "decompile_pcf=True");
        StringAssert.Contains(promptText, "DO NOT stop at `rea_plugin` extraction");
        StringAssert.Contains(promptText, "ilspycmd -p -o decompiled");
        StringAssert.Contains(promptText, "devkit server");
        Assert.Throws<ArgumentException>(() => DevKitPrompts.SolutionRea("AuthType=ClientSecret;Url=https://prod.crm.dynamics.com;ClientSecret=secret", "DEV2", "ContosoManaged"));
    }

    [TestMethod]
    public async Task DevKitPrompts_SolutionRea_McpPromptsGet_HandlesEmptyArgsAndStringBoolFlags()
    {
        var method = typeof(DevKitPrompts).GetMethod(nameof(DevKitPrompts.SolutionRea), BindingFlags.Public | BindingFlags.Static)!;
        var prompt = McpServerPrompt.Create(method);

        static ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.GetPromptRequestParams> CreateRequest(
            Dictionary<string, System.Text.Json.JsonElement>? args)
        {
            var req = (ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.GetPromptRequestParams>)
                System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
                    typeof(ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.GetPromptRequestParams>));
            req.Params = new ModelContextProtocol.Protocol.GetPromptRequestParams
            {
                Name = "solution_rea",
                Arguments = args
            };
            return req;
        }

        static Dictionary<string, System.Text.Json.JsonElement> StringArgs(params (string Key, string Value)[] pairs)
        {
            var dict = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal);
            foreach (var (k, v) in pairs)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(v));
                dict[k] = doc.RootElement.Clone();
            }
            return dict;
        }

        // 1. No args (null) — simulates MCP clients calling prompts/get immediately on slash command selection
        var resNull = await prompt.GetAsync(CreateRequest(null), System.Threading.CancellationToken.None);
        Assert.HasCount(1, resNull.Messages);
        var textNull = ((ModelContextProtocol.Protocol.TextContentBlock)resNull.Messages[0].Content).Text;
        StringAssert.Contains(textNull, "Missing required parameters (source_env, target_env, solution_name)");
        StringAssert.Contains(textNull, "get_context(action='connections')");

        // 2. Empty dictionary
        var resEmpty = await prompt.GetAsync(CreateRequest(StringArgs()), System.Threading.CancellationToken.None);
        Assert.HasCount(1, resEmpty.Messages);

        // 3. Empty strings for all fields
        var resBlanks = await prompt.GetAsync(CreateRequest(StringArgs(
            ("source_env", ""),
            ("target_env", ""),
            ("solution_name", ""),
            ("target_solution_name", ""),
            ("decompile_pcf", ""),
            ("include_seed_data", ""))), System.Threading.CancellationToken.None);
        Assert.HasCount(1, resBlanks.Messages);

        // 4. Required args + string boolean "false" (MCP prompts/get always sends string values)
        var resFalse = await prompt.GetAsync(CreateRequest(StringArgs(
            ("source_env", "PROD"),
            ("target_env", "DEV2"),
            ("solution_name", "ContosoManaged"),
            ("decompile_pcf", "false"))), System.Threading.CancellationToken.None);
        var textFalse = ((ModelContextProtocol.Protocol.TextContentBlock)resFalse.Messages[0].Content).Text;
        StringAssert.Contains(textFalse, "decompile_pcf=False");
        Assert.IsFalse(textFalse.Contains("Missing required parameters", StringComparison.Ordinal));

        // 5. Required args + string boolean "true"
        var resTrue = await prompt.GetAsync(CreateRequest(StringArgs(
            ("source_env", "PROD"),
            ("target_env", "DEV2"),
            ("solution_name", "ContosoManaged"),
            ("decompile_pcf", "true"))), System.Threading.CancellationToken.None);
        var textTrue = ((ModelContextProtocol.Protocol.TextContentBlock)resTrue.Messages[0].Content).Text;
        StringAssert.Contains(textTrue, "decompile_pcf=True");
        StringAssert.Contains(textTrue, "PCF Mode 2 requested");
    }

    [TestMethod]
    public async Task ReadInstructionTool_SolutionReaGuide_ReturnsAllFourSectionsCleanly()
    {
        var raw = InstructionResources.SolutionReaGuide();
        StringAssert.Contains(raw, "## `preflight_gate`");
        StringAssert.Contains(raw, "## `checkpoint_layout`");
        StringAssert.Contains(raw, "## `replay_order`");
        StringAssert.Contains(raw, "## `hard_limitations`");

        var tool = new ReadInstructionTool();
        var result = await tool.read_instruction(
            JsonValue.Create("docs://solution_rea_guide"),
            JsonValue.Create("preflight_gate, checkpoint_layout, replay_order, hard_limitations"));

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var text = result.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        StringAssert.Contains(text, "ismanaged != true");
        StringAssert.Contains(text, "auto-delete temp solution");
        StringAssert.Contains(text, "manage_logic(resource='bpf', action='create_definition'");
        StringAssert.Contains(text, "DataSource Virtual Table (built-in provider b2112a7e-...) -> Build & Deploy DataProvider Plugin Assembly -> Create EntityDataProvider & EntityDataSource record -> Create Virtual Table -> Create Lookups/Views/Forms/SiteMap referencing the Virtual Table");
        StringAssert.Contains(text, "DO NOT stop at `rea_plugin` extraction");
    }

    [TestMethod]
    public async Task Phase8Audit_EnterpriseBundleOrder_DeferredActivation_Idempotency_And_ConnectorExtendedGaps()
    {
        // P1-08: Verify canonical order queue -> template -> sla -> slaitem -> activate sla -> routingrule -> routingruleitem -> convertrule -> convertruleitem + custom seed + idempotent re-run
        var eventLog = new List<string>();
        var createdIds = new HashSet<Guid>();
        var activatedIds = new HashSet<Guid>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entity, id, _) =>
        {
            if (createdIds.Contains(id))
            {
                var row = new Entity(entity, id);
                row["statecode"] = new OptionSetValue(activatedIds.Contains(id) ? 1 : 0);
                return row;
            }
            throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                new System.ServiceModel.FaultReason("Does Not Exist"));
        };
        fake.OnCreate = e =>
        {
            var id = e.Id != Guid.Empty ? e.Id : Guid.NewGuid();
            createdIds.Add(id);
            eventLog.Add($"create:{e.LogicalName}");
            return id;
        };
        fake.OnExecute = req =>
        {
            if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer)
                return BuildMetadataResponse(rer.LogicalName);
            if (req is Microsoft.Crm.Sdk.Messages.SetStateRequest ss)
            {
                activatedIds.Add(ss.EntityMoniker.Id);
                eventLog.Add($"activate:{ss.EntityMoniker.LogicalName}");
                return new Microsoft.Crm.Sdk.Messages.SetStateResponse();
            }
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        var bundle = new Dictionary<string, IReadOnlyList<Entity>>
        {
            ["convertruleitem"] = [new Entity("convertruleitem", Guid.NewGuid()) { ["name"] = "CR Item" }],
            ["sla"] = [new Entity("sla", Guid.NewGuid()) { ["name"] = "Gold SLA" }],
            ["queue"] = [new Entity("queue", Guid.NewGuid()) { ["name"] = "Support Queue" }],
            ["slaitem"] = [new Entity("slaitem", Guid.NewGuid()) { ["name"] = "SLA Item 1" }],
            ["template"] = [new Entity("template", Guid.NewGuid()) { ["title"] = "Welcome Email" }],
            ["routingrule"] = [new Entity("routingrule", Guid.NewGuid()) { ["name"] = "Case Routing" }],
            ["routingruleitem"] = [new Entity("routingruleitem", Guid.NewGuid()) { ["name"] = "Rule 1" }],
            ["convertrule"] = [new Entity("convertrule", Guid.NewGuid()) { ["name"] = "Email to Case" }],
            ["con_seedsetting"] = [new Entity("con_seedsetting", Guid.NewGuid()) { ["con_key"] = "MaxRetry" }]
        };

        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var idMap = new IdMapStore();

        var firstRun = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(ctx, fake.Client, bundle, idMap);
        Assert.HasCount(9, firstRun);

        // Verify strict topological order + children created BEFORE parent activation
        CollectionAssert.AreEqual(
            new[]
            {
                "create:queue",
                "create:template",
                "create:sla",
                "create:slaitem",
                "activate:sla",
                "create:routingrule",
                "create:routingruleitem",
                "activate:routingrule",
                "create:convertrule",
                "create:convertruleitem",
                "activate:convertrule",
                "create:con_seedsetting"
            },
            eventLog);

        // Idempotent second run must NOT duplicate any records AND must NOT invoke SetStateRequest (R2-04)
        eventLog.Clear();
        var secondRun = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(ctx, fake.Client, bundle, idMap);
        Assert.IsTrue(secondRun.All(r => r.CreatedCount == 0 && r.SkippedExistingCount == 1 && r.ActivatedCount == 0));
        Assert.IsFalse(eventLog.Any(e => e.StartsWith("create:", StringComparison.Ordinal)));
        Assert.IsFalse(eventLog.Any(e => e.StartsWith("activate:", StringComparison.Ordinal)), "Re-run must perform ZERO SetState calls.");

        // P2-08 / R2-08: Extended connector metadata columns (including Image byte[] iconblob) extracted and surfaced
        var connId = Guid.NewGuid();
        var pngHeader = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        using var fakeConn = new FakeSdkClient();
        fakeConn.OnRetrieve = (entity, id, _) => new Entity("connector", id)
        {
            ["name"] = "con_custom_api",
            ["displayname"] = "Custom API",
            ["openapidefinition"] = "{\"swagger\":\"2.0\"}",
            ["connectionparametersets"] = "{\"values\":[]}",
            ["customcodeblobcontent"] = "public class Script {}",
            ["scriptoperations"] = "[\"Op1\"]",
            ["iconblob"] = pngHeader,
            ["iconbrandcolor"] = "#0078D4",
            ["capabilities"] = "[\"actions\"]"
        };
        var extracted = EnterpriseConfigReplayHelper.ExtractCustomConnector(fakeConn.Client, connId);
        Assert.AreEqual("public class Script {}", extracted.CustomCodeBlobContent);
        Assert.AreEqual(Convert.ToBase64String(pngHeader), extracted.IconBlob);
        Assert.AreEqual("#0078D4", extracted.IconBrandColor);
        Assert.AreEqual("[\"actions\"]", extracted.CapabilitiesJson);
        Assert.IsFalse(extracted.ExtendedMetadataFallback);

        // Dry-check checklist generation
        fakeConn.OnRetrieveMultiple = _ => new EntityCollection();
        fakeConn.OnExecute = req => req is Microsoft.Crm.Sdk.Messages.ImportSolutionRequest
            ? new Microsoft.Crm.Sdk.Messages.ImportSolutionResponse()
            : throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        var deployRes = await EnterpriseConfigReplayHelper.DeployCustomConnectorAsync(
            ctx, fakeConn.Client, extracted, new MiniSolutionPublisher("contoso", "Contoso", "con", 10000), "ContosoUnmanaged");
        Assert.IsTrue(deployRes.PostDeployChecklist.Any(c => c.Contains("customcodeblobcontent")));
        Assert.IsTrue(deployRes.PostDeployChecklist.Any(c => c.Contains("connectionparametersets")));
        Assert.IsTrue(deployRes.PostDeployChecklist.Any(c => c.Contains("iconblob")));
        Assert.IsTrue(deployRes.PostDeployChecklist.Any(c => c.Contains("capabilities")));
    }

    [TestMethod]
    public async Task Phase8ReAudit_R2_04_R2_08_R2_10_Collision_ChildFailure_PermissionDenied_And_ConnectorFallback()
    {
        var ctx = new McpExecutionContext(false, bypassElicitation: true);

        // 1. R2-04: GUID collision without IdMapStore provenance -> 0 Creates, 0 SetState, CollisionCount=1
        var collidedSlaId = Guid.NewGuid();
        var setStateCalls = 0;
        var createCalls = 0;
        using (var fake = new FakeSdkClient())
        {
            fake.OnRetrieve = (entity, id, _) => new Entity(entity, id); // already exists on target!
            fake.OnCreate = _ => { createCalls++; return Guid.NewGuid(); };
            fake.OnExecute = req =>
            {
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer) return BuildMetadataResponse(rer.LogicalName);
                if (req is Microsoft.Crm.Sdk.Messages.SetStateRequest) { setStateCalls++; return new Microsoft.Crm.Sdk.Messages.SetStateResponse(); }
                throw new InvalidOperationException();
            };

            var bundle = new Dictionary<string, IReadOnlyList<Entity>>
            {
                ["sla"] = [new Entity("sla", collidedSlaId) { ["name"] = "Existing Different SLA" }]
            };
            var res = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(ctx, fake.Client, bundle, new IdMapStore());
            Assert.AreEqual(0, createCalls);
            Assert.AreEqual(0, setStateCalls, "Collided parent record MUST NOT be activated.");
            Assert.AreEqual(1, res[0].CollisionCount);
            Assert.IsTrue(res[0].Warnings.Any(w => w.Contains("collision", StringComparison.OrdinalIgnoreCase)));
        }

        // 2. R2-04: Child failure prevents parent activation
        var newSlaId = Guid.NewGuid();
        var badItemId = Guid.NewGuid();
        setStateCalls = 0;
        using (var fake = new FakeSdkClient())
        {
            fake.OnRetrieve = (_, _, _) => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                new System.ServiceModel.FaultReason("Does Not Exist"));
            fake.OnCreate = e =>
            {
                if (e.LogicalName == "slaitem") throw new InvalidOperationException("Child item invalid");
                return e.Id != Guid.Empty ? e.Id : Guid.NewGuid();
            };
            fake.OnExecute = req =>
            {
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer) return BuildMetadataResponse(rer.LogicalName);
                if (req is Microsoft.Crm.Sdk.Messages.SetStateRequest) { setStateCalls++; return new Microsoft.Crm.Sdk.Messages.SetStateResponse(); }
                throw new InvalidOperationException();
            };

            var bundle = new Dictionary<string, IReadOnlyList<Entity>>
            {
                ["sla"] = [new Entity("sla", newSlaId) { ["name"] = "Gold SLA" }],
                ["slaitem"] = [new Entity("slaitem", badItemId) { ["name"] = "Broken Item" }]
            };
            var res = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(ctx, fake.Client, bundle, new IdMapStore());
            Assert.AreEqual(0, setStateCalls, "Parent MUST NOT be activated when child replay failed.");
            var slaRes = res.First(r => r.EntityLogicalName == "sla");
            Assert.IsTrue(slaRes.Warnings.Any(w => w.Contains("Skipped activating", StringComparison.OrdinalIgnoreCase)));
            var itemRes = res.First(r => r.EntityLogicalName == "slaitem");
            Assert.AreEqual(1, itemRes.FailedCount);
        }

        // 3. R2-10: Permission denied on Retrieve is NOT treated as NotFound (0 Creates, FailedCount=1)
        createCalls = 0;
        using (var fake = new FakeSdkClient())
        {
            fake.OnRetrieve = (_, _, _) => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220960, Message = "Principal user is missing prvReadQueue privilege" },
                new System.ServiceModel.FaultReason("Access Denied"));
            fake.OnCreate = _ => { createCalls++; return Guid.NewGuid(); };
            fake.OnExecute = req => req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer
                ? BuildMetadataResponse(rer.LogicalName)
                : throw new InvalidOperationException();

            var res = EnterpriseConfigReplayHelper.ReplayTableRecords(
                ctx, fake.Client, "queue", [new Entity("queue", Guid.NewGuid()) { ["name"] = "Q1" }]);
            Assert.AreEqual(0, createCalls, "Permission denied must NOT fall through to Create.");
            Assert.AreEqual(1, res.FailedCount);
            Assert.IsTrue(res.Warnings.Any(w => w.Contains("Access Denied", StringComparison.OrdinalIgnoreCase)));
        }

        // 4. R2-08: Connector without icon + extended column fallback explicitly reported
        using (var fakeConn = new FakeSdkClient())
        {
            var calls = 0;
            fakeConn.OnRetrieve = (_, id, cols) =>
            {
                calls++;
                if (calls == 1) throw new InvalidOperationException("Column iconblob not supported on old org");
                return new Entity("connector", id)
                {
                    ["name"] = "con_legacy",
                    ["displayname"] = "Legacy API",
                    ["openapidefinition"] = "{\"swagger\":\"2.0\"}"
                };
            };
            var extracted = EnterpriseConfigReplayHelper.ExtractCustomConnector(fakeConn.Client, Guid.NewGuid());
            Assert.IsNull(extracted.IconBlob);
            Assert.IsTrue(extracted.ExtendedMetadataFallback);
            StringAssert.Contains(extracted.FallbackWarning, "fell back to core columns");

            fakeConn.OnRetrieveMultiple = _ => new EntityCollection();
            var deployRes = await EnterpriseConfigReplayHelper.DeployCustomConnectorAsync(
                ctx, fakeConn.Client, extracted, new MiniSolutionPublisher("contoso", "Contoso", "con", 10000), "ContosoUnmanaged");
            Assert.IsTrue(deployRes.PostDeployChecklist.Any(c => c.Contains("fell back to core columns")));
        }
    }

    [TestMethod]
    public void Phase8Round3_R3_02_ParentCollisionBlocksChild_ChildCollisionBlocksActivation_And_TableScopedProvenance()
    {
        var ctx = new McpExecutionContext(false, bypassElicitation: true);

        // 1. Parent SLA collides on target -> child SLAItem MUST NOT be created or linked to unverified parent GUID
        var collidedSlaId = Guid.NewGuid();
        var childItemId = Guid.NewGuid();
        var createdEntities = new List<Entity>();
        var setStateCalls = 0;
        using (var fake = new FakeSdkClient())
        {
            fake.OnRetrieve = (entity, id, _) =>
            {
                if (entity == "sla" && id == collidedSlaId)
                    return new Entity("sla", collidedSlaId);
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist"));
            };
            fake.OnCreate = e => { createdEntities.Add(e); return e.Id != Guid.Empty ? e.Id : Guid.NewGuid(); };
            fake.OnExecute = req =>
            {
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer) return BuildMetadataResponse(rer.LogicalName);
                if (req is Microsoft.Crm.Sdk.Messages.SetStateRequest) { setStateCalls++; return new Microsoft.Crm.Sdk.Messages.SetStateResponse(); }
                throw new InvalidOperationException();
            };

            var bundle = new Dictionary<string, IReadOnlyList<Entity>>
            {
                ["sla"] = [new Entity("sla", collidedSlaId) { ["name"] = "Collided SLA" }],
                ["slaitem"] = [new Entity("slaitem", childItemId) { ["name"] = "Child Item", ["slaid"] = new EntityReference("sla", collidedSlaId) }]
            };
            var res = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(ctx, fake.Client, bundle, new IdMapStore());
            Assert.AreEqual(0, createdEntities.Count, "Child referencing collided parent MUST NOT be created.");
            Assert.AreEqual(0, setStateCalls, "Collided parent MUST NOT be activated.");
            var itemRes = res.First(r => r.EntityLogicalName == "slaitem");
            Assert.AreEqual(1, itemRes.FailedCount);
            Assert.IsTrue(itemRes.Warnings.Any(w => w.Contains("Blocked lookup 'slaid'", StringComparison.OrdinalIgnoreCase)));
        }

        // 2. Newly created SLA + child SLAItem collides on target -> newly created SLA MUST NOT be activated
        var freshSlaId = Guid.NewGuid();
        var collidedChildId = Guid.NewGuid();
        setStateCalls = 0;
        createdEntities.Clear();
        using (var fake = new FakeSdkClient())
        {
            fake.OnRetrieve = (entity, id, _) =>
            {
                if (entity == "slaitem" && id == collidedChildId)
                    return new Entity("slaitem", collidedChildId);
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist"));
            };
            fake.OnCreate = e => { createdEntities.Add(e); return e.Id != Guid.Empty ? e.Id : Guid.NewGuid(); };
            fake.OnExecute = req =>
            {
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer) return BuildMetadataResponse(rer.LogicalName);
                if (req is Microsoft.Crm.Sdk.Messages.SetStateRequest) { setStateCalls++; return new Microsoft.Crm.Sdk.Messages.SetStateResponse(); }
                throw new InvalidOperationException();
            };

            var bundle = new Dictionary<string, IReadOnlyList<Entity>>
            {
                ["sla"] = [new Entity("sla", freshSlaId) { ["name"] = "Fresh SLA" }],
                ["slaitem"] = [new Entity("slaitem", collidedChildId) { ["name"] = "Collided Child", ["slaid"] = new EntityReference("sla", freshSlaId) }]
            };
            var res = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(ctx, fake.Client, bundle, new IdMapStore());
            Assert.AreEqual(1, createdEntities.Count);
            Assert.AreEqual(0, setStateCalls, "Parent MUST NOT be activated when dependent child had a GUID collision.");
            var slaRes = res.First(r => r.EntityLogicalName == "sla");
            Assert.IsTrue(slaRes.Warnings.Any(w => w.Contains("collision", StringComparison.OrdinalIgnoreCase)));
            Assert.AreEqual(1, res.First(r => r.EntityLogicalName == "slaitem").CollisionCount);
        }

        // 3. Same GUID across DIFFERENT tables (queue in IdMapStore, sla on target) -> sla is detected as collision, NOT verified replay!
        var sharedGuid = Guid.NewGuid();
        var idMap = new IdMapStore();
        idMap.Record(sharedGuid, sharedGuid, "queue");
        using (var fake = new FakeSdkClient())
        {
            fake.OnRetrieve = (entity, id, _) => new Entity(entity, id);
            fake.OnExecute = req => req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer
                ? BuildMetadataResponse(rer.LogicalName)
                : throw new InvalidOperationException();
            var res = EnterpriseConfigReplayHelper.ReplayTableRecords(
                ctx, fake.Client, "sla", [new Entity("sla", sharedGuid) { ["name"] = "SLA With Queue GUID" }], idMap);
            Assert.AreEqual(0, res.CreatedCount);
            Assert.AreEqual(1, res.CollisionCount, "IdMapStore entry for 'queue' must NOT satisfy provenance for 'sla'.");
        }
    }

    [TestMethod]
    public void Phase8Round3_R3_05_StrictNotFound_And_MetadataTimeoutNeverFallBackToCreate()
    {
        var ctx = new McpExecutionContext(false, bypassElicitation: true);

        // 1. FaultException containing generic "not found" (NOT Dataverse ObjectDoesNotExist -2147220969) must NOT fall through to Create
        var creates = 0;
        using (var fake = new FakeSdkClient())
        {
            fake.OnRetrieve = (_, _, _) => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220891, Message = "DNS route not found" },
                new System.ServiceModel.FaultReason("DNS route not found"));
            fake.OnCreate = _ => { creates++; return Guid.NewGuid(); };

            var res = EnterpriseConfigReplayHelper.ReplayTableRecords(
                ctx, fake.Client, "queue", [new Entity("queue", Guid.NewGuid()) { ["name"] = "Q" }]);
            Assert.AreEqual(0, creates, "Generic 'not found' fault must NOT be treated as record absent.");
            Assert.AreEqual(1, res.FailedCount);
        }

        // 2. TimeoutException on RetrieveEntityRequest (metadata) must NOT fall back to unrestricted Create
        creates = 0;
        using (var fake = new FakeSdkClient())
        {
            fake.OnExecute = _ => throw new TimeoutException("Metadata endpoint timed out");
            fake.OnCreate = _ => { creates++; return Guid.NewGuid(); };

            var res = EnterpriseConfigReplayHelper.ReplayTableRecords(
                ctx, fake.Client, "queue", [new Entity("queue", Guid.NewGuid()) { ["name"] = "Q" }]);
            Assert.AreEqual(0, creates, "Metadata TimeoutException must fail closed with 0 Creates.");
            Assert.AreEqual(1, res.FailedCount);
            Assert.IsTrue(res.Warnings.Any(w => w.Contains("timed out", StringComparison.OrdinalIgnoreCase)));
        }
    }

    [TestMethod]
    public void Phase8Round4_R4_05_CrossBatchParentProvenance_FailClosed_Remap_And_ExternalLookups()
    {
        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var srcSlaId = Guid.NewGuid();
        var remappedSlaId = Guid.NewGuid();
        var item1Id = Guid.NewGuid();
        var extBuId = Guid.NewGuid();

        static FakeSdkClient BuildTargetFake(List<Entity> created, ref int setStates, HashSet<(string, Guid)>? existing = null)
        {
            var fake = new FakeSdkClient();
            fake.OnRetrieve = (entity, id, _) =>
            {
                if (existing != null && existing.Contains((entity, id)))
                    return new Entity(entity, id);
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist"));
            };
            fake.OnCreate = e => { created.Add(e); return e.Id != Guid.Empty ? e.Id : Guid.NewGuid(); };
            fake.OnExecute = req =>
            {
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer)
                    return BuildMetadataResponse(rer.LogicalName);
                if (req is Microsoft.Crm.Sdk.Messages.SetStateRequest)
                    return new Microsoft.Crm.Sdk.Messages.SetStateResponse();
                throw new InvalidOperationException();
            };
            return fake;
        }

        // 1. Child-only replay without parent mapping in IdMapStore -> FAIL CLOSED (0 creates)
        {
            var created = new List<Entity>();
            var setStates = 0;
            using var fake = BuildTargetFake(created, ref setStates);
            var res = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(
                ctx, fake.Client,
                new Dictionary<string, IReadOnlyList<Entity>>
                {
                    ["slaitem"] = [new Entity("slaitem", item1Id) { ["name"] = "Orphan Item", ["slaid"] = new EntityReference("sla", srcSlaId) }]
                },
                new IdMapStore());
            Assert.AreEqual(0, created.Count, "Child-only replay without verified parent provenance must fail closed.");
            Assert.AreEqual(1, res.First().FailedCount);
            Assert.IsTrue(res.First().Warnings.Any(w => w.Contains("Unverified parent provenance", StringComparison.OrdinalIgnoreCase)));
        }

        // 2. Same GUID recorded under 'queue' does NOT satisfy provenance for 'sla'
        {
            var created = new List<Entity>();
            var setStates = 0;
            using var fake = BuildTargetFake(created, ref setStates);
            var idMap = new IdMapStore();
            idMap.Record(srcSlaId, Guid.NewGuid(), "queue");
            var res = EnterpriseConfigReplayHelper.ReplayTableRecords(
                ctx, fake.Client, "slaitem",
                [new Entity("slaitem", item1Id) { ["name"] = "CrossTable Item", ["slaid"] = new EntityReference("sla", srcSlaId) }],
                idMap);
            Assert.AreEqual(0, created.Count, "Mapping for 'queue' must NOT satisfy 'sla' parent provenance.");
            Assert.AreEqual(1, res.FailedCount);
        }

        // 3. Verified remapped parent in persisted IdMapStore + legitimate external lookup (businessunit) -> SUCCEEDS with remapped slaid & preserved external lookup
        {
            var created = new List<Entity>();
            var setStates = 0;
            using var fake = BuildTargetFake(created, ref setStates);
            var saved = new IdMapStore();
            saved.Record(srcSlaId, remappedSlaId, "sla");
            var reloaded = IdMapStore.ParseJson(saved.ToJson());

            var res = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(
                ctx, fake.Client,
                new Dictionary<string, IReadOnlyList<Entity>>
                {
                    ["slaitem"] =
                    [
                        new Entity("slaitem", item1Id)
                        {
                            ["name"] = "Remapped Child",
                            ["slaid"] = new EntityReference("sla", srcSlaId),
                            ["businessunitid"] = new EntityReference("businessunit", extBuId)
                        }
                    ]
                },
                reloaded);
            Assert.AreEqual(1, created.Count);
            Assert.AreEqual(0, res.First().FailedCount);
            Assert.AreEqual(remappedSlaId, created[0].GetAttributeValue<EntityReference>("slaid").Id);
            Assert.AreEqual(extBuId, created[0].GetAttributeValue<EntityReference>("businessunitid").Id);
        }

        // 4. Mixed bundle: sla1 succeeds, sla2 collides -> item1 created, item2 blocked, 0 SetState activations
        {
            var sla1 = Guid.NewGuid();
            var sla2 = Guid.NewGuid();
            var c1 = Guid.NewGuid();
            var c2 = Guid.NewGuid();
            var created = new List<Entity>();
            var setStateCalls = 0;
            var existing = new HashSet<(string, Guid)> { ("sla", sla2) };
            using var fake = new FakeSdkClient();
            fake.OnRetrieve = (entity, id, _) =>
            {
                if (existing.Contains((entity, id)))
                    return new Entity(entity, id);
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist"));
            };
            fake.OnCreate = e => { created.Add(e); return e.Id != Guid.Empty ? e.Id : Guid.NewGuid(); };
            fake.OnExecute = req =>
            {
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer)
                    return BuildMetadataResponse(rer.LogicalName);
                if (req is Microsoft.Crm.Sdk.Messages.SetStateRequest) { setStateCalls++; return new Microsoft.Crm.Sdk.Messages.SetStateResponse(); }
                throw new InvalidOperationException();
            };

            var res = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(
                ctx, fake.Client,
                new Dictionary<string, IReadOnlyList<Entity>>
                {
                    ["sla"] =
                    [
                        new Entity("sla", sla1) { ["name"] = "SLA 1" },
                        new Entity("sla", sla2) { ["name"] = "SLA 2 Collided" }
                    ],
                    ["slaitem"] =
                    [
                        new Entity("slaitem", c1) { ["name"] = "Item 1", ["slaid"] = new EntityReference("sla", sla1) },
                        new Entity("slaitem", c2) { ["name"] = "Item 2", ["slaid"] = new EntityReference("sla", sla2) }
                    ]
                },
                new IdMapStore());

            Assert.AreEqual(2, created.Count, "Only sla1 and item1 should be created.");
            Assert.AreEqual(0, setStateCalls, "sla1 must NOT be activated when slaitem batch had failures.");
            Assert.AreEqual(1, res.First(r => r.EntityLogicalName == "sla").CollisionCount);
            Assert.AreEqual(1, res.First(r => r.EntityLogicalName == "slaitem").FailedCount);
        }
    }

    [TestMethod]
    public void Phase8Round4_R4_08_MetadataPolicyFailClosed_And_StrictObjectDoesNotExistOnly()
    {
        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var qId = Guid.NewGuid();
        Entity MakeQueue() => new("queue", qId) { ["name"] = "Support" };

        // 1-7: Metadata failures (null metadata, empty attributes, InvalidOperationException, NotSupportedException, FaultException, TimeoutException, HttpRequestException) MUST fail closed with 0 Creates
        var metadataFailureCases = new (string Name, Func<OrganizationRequest, OrganizationResponse> Handler)[]
        {
            ("null_metadata", _ => new Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse()),
            ("empty_attributes", req =>
            {
                var meta = new Microsoft.Xrm.Sdk.Metadata.EntityMetadata();
                typeof(Microsoft.Xrm.Sdk.Metadata.EntityMetadata).GetProperty("LogicalName")!.SetValue(meta, "queue");
                typeof(Microsoft.Xrm.Sdk.Metadata.EntityMetadata).GetProperty("PrimaryIdAttribute")!.SetValue(meta, "queueid");
                typeof(Microsoft.Xrm.Sdk.Metadata.EntityMetadata).GetProperty("Attributes")!.SetValue(meta, Array.Empty<Microsoft.Xrm.Sdk.Metadata.AttributeMetadata>());
                var resp = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = meta;
                return resp;
            }),
            ("invalid_operation", _ => throw new InvalidOperationException("Metadata invalid state")),
            ("not_supported", _ => throw new NotSupportedException("RetrieveEntityRequest not supported")),
            ("fault_exception", _ => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220960, Message = "Metadata denied" },
                new System.ServiceModel.FaultReason("Metadata denied"))),
            ("timeout", _ => throw new TimeoutException("Metadata timeout")),
            ("http_request_error", _ => throw new System.Net.Http.HttpRequestException("Gateway 503"))
        };

        foreach (var (caseName, handler) in metadataFailureCases)
        {
            var creates = 0;
            using var fake = new FakeSdkClient
            {
                OnExecute = handler,
                OnCreate = _ => { creates++; return Guid.NewGuid(); }
            };
            var res = EnterpriseConfigReplayHelper.ReplayTableRecords(ctx, fake.Client, "queue", [MakeQueue()]);
            Assert.AreEqual(0, creates, $"Case '{caseName}' MUST fail closed with 0 Creates.");
            Assert.AreEqual(1, res.FailedCount, $"Case '{caseName}' must report FailedCount=1.");
        }

        // 8: Permission denied on Retrieve -> 0 Creates, FailedCount=1
        {
            var creates = 0;
            using var fake = new FakeSdkClient
            {
                OnExecute = req => req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer
                    ? BuildMetadataResponse(rer.LogicalName)
                    : throw new InvalidOperationException(),
                OnRetrieve = (_, _, _) => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220960, Message = "Access denied" },
                    new System.ServiceModel.FaultReason("Access denied")),
                OnCreate = _ => { creates++; return Guid.NewGuid(); }
            };
            var res = EnterpriseConfigReplayHelper.ReplayTableRecords(ctx, fake.Client, "queue", [MakeQueue()]);
            Assert.AreEqual(0, creates);
            Assert.AreEqual(1, res.FailedCount);
        }

        // 9: Wrong fault code whose message contains "Does Not Exist" -> MUST NOT be treated as record absent (both EnterpriseConfigReplayHelper & GuidPreservationHelper)
        {
            var creates = 0;
            using var fake = new FakeSdkClient
            {
                OnExecute = req => req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer
                    ? BuildMetadataResponse(rer.LogicalName)
                    : throw new InvalidOperationException(),
                OnRetrieve = (_, _, _) => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220891, Message = "Entity Does Not Exist in proxy cache" },
                    new System.ServiceModel.FaultReason("Does Not Exist")),
                OnCreate = _ => { creates++; return Guid.NewGuid(); }
            };
            var res = EnterpriseConfigReplayHelper.ReplayTableRecords(ctx, fake.Client, "queue", [MakeQueue()]);
            Assert.AreEqual(0, creates, "Non-ObjectDoesNotExist fault containing 'Does Not Exist' MUST NOT fall through to Create.");
            Assert.AreEqual(1, res.FailedCount);

            Assert.Throws<System.ServiceModel.FaultException<OrganizationServiceFault>>(() =>
                GuidPreservationHelper.ResolveCreateId(fake.Client, "queue", qId));
        }

        // 10: Genuine Dataverse ObjectDoesNotExist (-2147220969) -> treated as absent, Create succeeds
        {
            var creates = 0;
            using var fake = new FakeSdkClient
            {
                OnExecute = req => req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer
                    ? BuildMetadataResponse(rer.LogicalName)
                    : throw new InvalidOperationException(),
                OnRetrieve = (_, _, _) => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "queue With Id Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist")),
                OnCreate = e => { creates++; return e.Id; }
            };
            var res = EnterpriseConfigReplayHelper.ReplayTableRecords(ctx, fake.Client, "queue", [MakeQueue()]);
            Assert.AreEqual(1, creates);
            Assert.AreEqual(0, res.FailedCount);
            Assert.AreEqual(1, res.PreservedGuidCount);
        }
    }

    [TestMethod]
    public void Phase8Round5_R5_02_ActivationRetryOnDraftParents_And_ZeroMutationsWhenAlreadyActive()
    {
        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        foreach (var parentTable in new[] { "sla", "routingrule", "convertrule" })
        {
            var parentId = Guid.NewGuid();
            var states = new Dictionary<Guid, int>();
            var createCount = 0;
            var setStateCount = 0;
            var failFirstActivation = true;

            using var fake = new FakeSdkClient
            {
                OnRetrieve = (entity, id, _) =>
                {
                    if (states.TryGetValue(id, out var st))
                        return new Entity(entity, id) { ["statecode"] = new OptionSetValue(st) };
                    throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                        new System.ServiceModel.FaultReason("Does Not Exist"));
                },
                OnCreate = e =>
                {
                    createCount++;
                    states[e.Id] = 0; // Draft
                    return e.Id;
                },
                OnExecute = req =>
                {
                    if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer)
                        return BuildMetadataResponse(rer.LogicalName);
                    if (req is Microsoft.Crm.Sdk.Messages.SetStateRequest ss)
                    {
                        setStateCount++;
                        if (failFirstActivation)
                        {
                            failFirstActivation = false;
                            throw new InvalidOperationException("Transient activation failure");
                        }
                        states[ss.EntityMoniker.Id] = ss.State.Value;
                        return new Microsoft.Crm.Sdk.Messages.SetStateResponse();
                    }
                    throw new InvalidOperationException();
                }
            };

            var idMap = new IdMapStore();
            var bundle = new Dictionary<string, IReadOnlyList<Entity>>
            {
                [parentTable] = [new Entity(parentTable, parentId) { ["name"] = $"Test {parentTable}" }]
            };

            // Run 1: Create succeeds (1), SetState fails (1) -> FailedCount=1, record still Draft
            var r1 = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(ctx, fake.Client, bundle, idMap);
            Assert.AreEqual(1, createCount, parentTable);
            Assert.AreEqual(1, setStateCount, parentTable);
            Assert.AreEqual(1, r1[0].FailedCount, parentTable);
            Assert.AreEqual(0, states[parentId], $"{parentTable} must still be Draft after failed activation.");

            // Run 2 (Retry): Create skipped (still 1), SetState retried (2) -> FailedCount=0, ActivatedCount=1, record now Active
            var r2 = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(ctx, fake.Client, bundle, idMap);
            Assert.AreEqual(1, createCount, $"{parentTable} retry must NOT duplicate record.");
            Assert.AreEqual(2, setStateCount, $"{parentTable} retry MUST retry failed activation.");
            Assert.AreEqual(0, r2[0].FailedCount, parentTable);
            Assert.AreEqual(1, r2[0].ActivatedCount, parentTable);
            Assert.AreEqual(1, states[parentId], $"{parentTable} must now be Active.");

            // Run 3 (Already Active): 0 Creates, 0 extra SetState calls!
            var r3 = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(ctx, fake.Client, bundle, idMap);
            Assert.AreEqual(1, createCount, parentTable);
            Assert.AreEqual(2, setStateCount, $"{parentTable} already Active must NOT trigger unnecessary SetState.");
            Assert.AreEqual(0, r3[0].FailedCount, parentTable);
            Assert.AreEqual(0, r3[0].ActivatedCount, parentTable);
        }
    }

    private static Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse BuildMetadataResponse(
        string logicalName,
        params string[] extraValidForCreateAttrs)
    {
        var meta = new Microsoft.Xrm.Sdk.Metadata.EntityMetadata();
        typeof(Microsoft.Xrm.Sdk.Metadata.EntityMetadata).GetProperty("LogicalName")!.SetValue(meta, logicalName);
        typeof(Microsoft.Xrm.Sdk.Metadata.EntityMetadata).GetProperty("PrimaryIdAttribute")!.SetValue(meta, $"{logicalName}id");

        var defaults = new[]
        {
            "name", "title", "description", "subject", "body",
            "slaid", "routingruleid", "convertruleid", "businessunitid",
            "con_name", "con_queueid", "con_key", "con_value", "connectorid"
        };
        var attrs = defaults.Concat(extraValidForCreateAttrs)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n =>
            {
                var a = new Microsoft.Xrm.Sdk.Metadata.StringAttributeMetadata { LogicalName = n };
                typeof(Microsoft.Xrm.Sdk.Metadata.AttributeMetadata).GetProperty("IsValidForCreate")!.SetValue(a, (bool?)true);
                return (Microsoft.Xrm.Sdk.Metadata.AttributeMetadata)a;
            })
            .ToArray();
        typeof(Microsoft.Xrm.Sdk.Metadata.EntityMetadata).GetProperty("Attributes")!.SetValue(meta, attrs);

        var resp = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse();
        resp.Results["EntityMetadata"] = meta;
        return resp;
    }
}
