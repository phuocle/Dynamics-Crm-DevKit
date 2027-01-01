#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Tasks;

[TestClass]
[DoNotParallelize]
public sealed class TaskServerCustomApiPreflightAndExitCodeTests
{
    private FakeSdkClient _fake = null!;
    private string _workDir = null!;
    private string _originalCwd = null!;

    // Stateful in-memory Dataverse store to verify clean deploy + idempotent retry (zero duplicates)
    private readonly List<Entity> _assemblies = new();
    private readonly List<Entity> _pluginTypes = new();
    private readonly List<Entity> _steps = new();
    private readonly List<Entity> _customApis = new();
    private readonly List<Entity> _sdkMessages = new();
    private readonly List<EntityMetadata> _entities = new();
    private readonly List<string> _operationLog = new();
    private string? _failStepName;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _originalCwd = Directory.GetCurrentDirectory();
        _workDir = Path.Combine(Path.GetTempPath(), "devkit-server-preflight-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_workDir, "serverfiles"));
        Directory.SetCurrentDirectory(_workDir);

        _assemblies.Clear();
        _pluginTypes.Clear();
        _steps.Clear();
        _customApis.Clear();
        _sdkMessages.Clear();
        _entities.Clear();
        _operationLog.Clear();
        _failStepName = null;
        XrmHelper.EntitiesMetadata = new List<EntityMetadata>();

        var docMeta = TestMetadata.Entity("abiz_document", "Document", TestMetadata.String("abiz_name", "Name"));
        docMeta.GetType().GetProperty("ObjectTypeCode")?.SetValue(docMeta, 10042);
        _entities.Add(docMeta);

        _fake.OnRetrieveMultiple = query =>
        {
            if (query is not FetchExpression fe) return new EntityCollection();
            var fetch = fe.Query.Replace('"', '\'');

            if (fetch.Contains("<entity name='solution'"))
            {
                return new EntityCollection([new Entity("solution", Guid.NewGuid())
                {
                    ["uniquename"] = "abiz_union_hub",
                    ["p.customizationprefix"] = new AliasedValue("publisher", "customizationprefix", "abiz")
                }]);
            }
            if (fetch.Contains("<entity name='pluginassembly'"))
                return new EntityCollection(_assemblies);
            if (fetch.Contains("<entity name='plugintype'"))
                return new EntityCollection(_pluginTypes);
            if (fetch.Contains("<entity name='sdkmessageprocessingstep'"))
            {
                if (fetch.Contains("link-entity name='plugintype'"))
                {
                    // IsValidTypesWithCDSAsync query
                    var rows = _steps.Select(s =>
                    {
                        var ptId = s.GetAttributeValue<EntityReference>("plugintypeid")?.Id;
                        var pt = _pluginTypes.FirstOrDefault(p => p.Id == ptId);
                        var row = new Entity("sdkmessageprocessingstep", s.Id);
                        if (pt != null)
                            row["plugintype.typename"] = new AliasedValue("plugintype", "typename", pt.GetAttributeValue<string>("typename"));
                        return row;
                    }).ToList();
                    return new EntityCollection(rows);
                }
                return new EntityCollection(_steps);
            }
            if (fetch.Contains("<entity name='customapi'"))
                return new EntityCollection(_customApis);
            if (fetch.Contains("<entity name='sdkmessagefilter'"))
            {
                var filters = _sdkMessages
                    .Where(m => !string.Equals(m.GetAttributeValue<string>("_entity"), "none", StringComparison.OrdinalIgnoreCase))
                    .Select(m => new Entity("sdkmessagefilter", Guid.NewGuid())
                    {
                        ["primaryobjecttypecode"] = m.GetAttributeValue<string>("_entity"),
                        ["s.name"] = new AliasedValue("sdkmessage", "name", m.GetAttributeValue<string>("name")),
                        ["sdkmessagefilterid"] = Guid.NewGuid()
                    }).ToList();
                return new EntityCollection(filters);
            }
            if (fetch.Contains("<entity name='sdkmessage'"))
            {
                if (fetch.Contains("sdkmessagefilter"))
                {
                    var bound = _sdkMessages
                        .Where(m => !string.Equals(m.GetAttributeValue<string>("_entity"), "none", StringComparison.OrdinalIgnoreCase))
                        .Select(m => new Entity("sdkmessage", m.Id)
                        {
                            ["sdkmessageid"] = m.Id,
                            ["name"] = m.GetAttributeValue<string>("name"),
                            ["s.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", m.GetAttributeValue<string>("_entity"))
                        }).ToList();
                    return new EntityCollection(bound);
                }
                var unbound = _sdkMessages
                    .Where(m => string.Equals(m.GetAttributeValue<string>("_entity"), "none", StringComparison.OrdinalIgnoreCase))
                    .Select(m => new Entity("sdkmessage", m.Id)
                    {
                        ["sdkmessageid"] = m.Id,
                        ["name"] = m.GetAttributeValue<string>("name")
                    }).ToList();
                return new EntityCollection(unbound);
            }
            return new EntityCollection();
        };

        _fake.OnUpdate = entity =>
        {
            if (entity.LogicalName == "customapi")
            {
                var stored = _customApis.First(c => c.Id == entity.Id);
                stored["plugintypeid"] = entity.GetAttributeValue<EntityReference>("plugintypeid");
                _operationLog.Add($"CustomApi.Bind:{stored.GetAttributeValue<string>("uniquename")}");
            }
        };

        _fake.OnExecute = request =>
        {
            switch (request)
            {
                case RetrieveAllEntitiesRequest:
                    return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = _entities.ToArray() } };

                case CreateRequest create:
                    var target = create.Target;
                    var newId = target.Id == Guid.Empty ? Guid.NewGuid() : target.Id;
                    target.Id = newId;

                    if (target.LogicalName == "pluginassembly")
                    {
                        target["pluginassemblyid"] = newId;
                        _assemblies.Add(target);
                        _operationLog.Add($"Assembly.Create:{target.GetAttributeValue<string>("name")}");
                    }
                    else if (target.LogicalName == "plugintype")
                    {
                        target["plugintypeid"] = newId;
                        _pluginTypes.Add(target);
                        _operationLog.Add($"PluginType.Create:{target.GetAttributeValue<string>("typename")}");
                    }
                    else if (target.LogicalName == "sdkmessageprocessingstep")
                    {
                        var stepName = target.GetAttributeValue<string>("name") ?? "";
                        if (target.GetAttributeValue<EntityReference>("sdkmessageid") == null)
                            throw new InvalidOperationException("Attribute: sdkmessageid cannot be set to NULL");
                        if (!string.IsNullOrEmpty(_failStepName) && string.Equals(stepName, _failStepName, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"Simulated Dataverse fault on step '{stepName}'");

                        target["sdkmessageprocessingstepid"] = newId;
                        target["statecode"] = new OptionSetValue(0);
                        target["statuscode"] = new OptionSetValue(1);
                        _steps.Add(target);
                        _operationLog.Add($"Step.Create:{stepName}");
                    }
                    return new CreateResponse { Results = { ["id"] = newId } };

                case UpdateRequest update:
                    _operationLog.Add($"Update:{update.Target.LogicalName}");
                    return new UpdateResponse();

                default:
                    return new OrganizationResponse();
            }
        };
    }

    [TestCleanup]
    public void Cleanup()
    {
        XrmHelper.EntitiesMetadata = new List<EntityMetadata>();
        Directory.SetCurrentDirectory(_originalCwd);
        _fake.Dispose();
        Helper.TryDeleteDirectory(_workDir);
    }

    private string CompileUnionHubServerDll()
    {
        const string source = """
            using DynamicsCrm.DevKit.Shared.Models;
            using Microsoft.Xrm.Sdk;
            using System;

            namespace Abiz.UnionHub.Server
            {
                [CrmPluginRegistration(
                    Message = "abiz_custom_api",
                    EntityLogicalName = "none",
                    Name = "PostCustomApiAsynchronous",
                    PluginType = PluginType.Plugin,
                    Stage = StageEnum.PostOperation,
                    ExecutionMode = ExecutionModeEnum.Asynchronous,
                    ExecutionOrder = 1)]
                public class PostCustomApiAsynchronous : IPlugin
                {
                    public void Execute(IServiceProvider serviceProvider) { }
                }

                [CrmPluginRegistration(
                    Message = "abiz_custom_api",
                    EntityLogicalName = "none",
                    Name = "abiz_custom_api",
                    PluginType = PluginType.CustomApi,
                    Action = PluginStepOperationEnum.Activate)]
                public class AbizCustomApi : IPlugin
                {
                    public void Execute(IServiceProvider serviceProvider) { }
                }

                [CrmPluginRegistration(
                    Message = "Update",
                    EntityLogicalName = "abiz_document",
                    Name = "PostDocumentUpdate",
                    PluginType = PluginType.Plugin,
                    Stage = StageEnum.PostOperation,
                    ExecutionMode = ExecutionModeEnum.Synchronous,
                    FilteringAttributes = "abiz_name",
                    ExecutionOrder = 1)]
                public class PostDocumentUpdate : IPlugin
                {
                    public void Execute(IServiceProvider serviceProvider) { }
                }
            }
            """;

        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.ComponentModel.dll")),
            MetadataReference.CreateFromFile(typeof(Entity).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(DynamicsCrm.DevKit.Shared.Helper).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "netstandard.dll"))
        };
        var compilation = CSharpCompilation.Create(
            "Abiz.UnionHub.Server",
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var dllPath = Path.Combine(_workDir, "serverfiles", "Abiz.UnionHub.Server.dll");
        var emit = compilation.Emit(dllPath);
        Assert.IsTrue(emit.Success, string.Join(" | ", emit.Diagnostics));
        return dllPath;
    }

    private string WriteCliJson()
    {
        var jsonPath = Path.Combine(_workDir, "DynamicsCrm.DevKit.Cli.json");
        var json = JsonSerializer.Serialize(new
        {
            servers = new[]
            {
                new
                {
                    profile = "DEBUG",
                    folder = "serverfiles",
                    solution = "abiz_union_hub",
                    includefiles = new[] { "*.dll" },
                    excludefiles = Array.Empty<string>()
                }
            }
        });
        File.WriteAllText(jsonPath, json);
        return jsonPath;
    }

    private void SeedDocumentUpdateMessage()
    {
        var id = Guid.NewGuid();
        _sdkMessages.Add(new Entity("sdkmessage", id)
        {
            ["sdkmessageid"] = id,
            ["name"] = "Update",
            ["_entity"] = "abiz_document"
        });
    }

    private void SeedCustomApiAndSdkMessage()
    {
        var apiId = Guid.NewGuid();
        _customApis.Add(new Entity("customapi", apiId)
        {
            ["customapiid"] = apiId,
            ["uniquename"] = "abiz_custom_api",
            ["plugintypeid"] = null
        });
        var msgId = Guid.NewGuid();
        _sdkMessages.Add(new Entity("sdkmessage", msgId)
        {
            ["sdkmessageid"] = msgId,
            ["name"] = "abiz_custom_api",
            ["_entity"] = "none"
        });
    }

    [TestMethod]
    public async Task ServerCommand_CleanEnvMissingCustomApi_PreflightFailsWithNonZeroExitCode_ThenRetrySucceedsWithZeroDuplicates()
    {
        CompileUnionHubServerDll();
        var jsonPath = WriteCliJson();
        SeedDocumentUpdateMessage(); // Update exists, but abiz_custom_api + its sdkmessage do NOT exist yet!

        var cmd = new ServerCommand();
        var settings = new ServerCommandArgs
        {
            Json = jsonPath,
            Profile = "DEBUG",
            ServerType = "servers",
            ServiceClient = _fake.Client
        };

        // Run 1: Clean environment missing abiz_custom_api -> preflight catches BEFORE writing any step
        var ex = await Assert.ThrowsAsync<DevKitDeploymentException>(() => cmd.RunServerAsync(settings));
        StringAssert.Contains(ex.Message, "abiz_custom_api");
        StringAssert.Contains(ex.Message, "PostCustomApiAsynchronous");
        StringAssert.Contains(ex.Message, "Written");
        StringAssert.Contains(ex.Message, "Failed");

        Assert.AreEqual(1, _assemblies.Count, "Assembly deployed once before preflight stopped dependent steps.");
        Assert.AreEqual(0, _steps.Count, "Preflight must stop before writing dependent sdkmessageprocessingstep records.");
        Assert.AreEqual(0, _pluginTypes.Count, "Preflight must stop before writing plugintype/steps.");

        // Provision abiz_custom_api + its sdkmessage in Dataverse, then retry
        SeedCustomApiAndSdkMessage();
        _operationLog.Clear();

        await cmd.RunServerAsync(settings);

        Assert.AreEqual(1, _assemblies.Count, "Retry must NOT create duplicate pluginassembly.");
        Assert.AreEqual(2, _steps.Count, "Both PostCustomApiAsynchronous and PostDocumentUpdate must be registered.");
        Assert.IsTrue(_steps.All(s => s.GetAttributeValue<EntityReference>("sdkmessageid") != null));

        // Verify CustomApi binds BEFORE PostCustomApiAsynchronous step is created
        var customApiBindIdx = _operationLog.IndexOf("CustomApi.Bind:abiz_custom_api");
        var postCustomApiStepIdx = _operationLog.IndexOf("Step.Create:PostCustomApiAsynchronous");
        Assert.IsTrue(customApiBindIdx >= 0 && postCustomApiStepIdx >= 0, string.Join(", ", _operationLog));
        Assert.IsTrue(customApiBindIdx < postCustomApiStepIdx,
            $"CustomApi must bind before dependent plugin step. Log: {string.Join(" -> ", _operationLog)}");

        // Run 3: Idempotent re-run creates ZERO duplicate records
        _operationLog.Clear();
        await cmd.RunServerAsync(settings);
        Assert.AreEqual(1, _assemblies.Count);
        Assert.AreEqual(2, _steps.Count);
        Assert.IsFalse(_operationLog.Any(op => op.StartsWith("Assembly.Create:") || op.StartsWith("Step.Create:")),
            $"Idempotent re-run must not recreate records: {string.Join(", ", _operationLog)}");
    }

    [TestMethod]
    public async Task ServerCommand_PartialStepFailure_ReturnsNonZeroExitCodeWithWrittenAndFailedList_ThenRetryCreatesNoDuplicates()
    {
        CompileUnionHubServerDll();
        var jsonPath = WriteCliJson();
        SeedDocumentUpdateMessage();
        SeedCustomApiAndSdkMessage();

        // Let CustomApi + PostCustomApiAsynchronous succeed, then fail PostDocumentUpdate!
        _failStepName = "PostDocumentUpdate";

        var cmd = new ServerCommand();
        var settings = new ServerCommandArgs
        {
            Json = jsonPath,
            Profile = "DEBUG",
            ServerType = "servers",
            ServiceClient = _fake.Client
        };

        // Run 1: Partial failure -> DevKitDeploymentException (mapped by DevKitCommand to ExitCodes.RuntimeError = 1)
        var ex = await Assert.ThrowsAsync<DevKitDeploymentException>(() => cmd.RunServerAsync(settings));
        StringAssert.Contains(ex.Message, "CustomApi 'abiz_custom_api'");
        StringAssert.Contains(ex.Message, "PostCustomApiAsynchronous");
        StringAssert.Contains(ex.Message, "PostDocumentUpdate");
        StringAssert.Contains(ex.Message, "Simulated Dataverse fault");

        Assert.AreEqual(1, _assemblies.Count);
        Assert.AreEqual(1, _steps.Count, "Only PostCustomApiAsynchronous was written before PostDocumentUpdate failed.");

        // Run 2: Fix failure and retry -> PostDocumentUpdate registers, zero duplicates for assembly or PostCustomApiAsynchronous!
        _failStepName = null;
        await cmd.RunServerAsync(settings);

        Assert.AreEqual(1, _assemblies.Count, "Retry must not duplicate pluginassembly.");
        Assert.AreEqual(2, _steps.Count, "Retry must result in exactly 2 steps with no duplicates.");
        Assert.AreEqual(1, _steps.Count(s => s.GetAttributeValue<string>("name") == "PostCustomApiAsynchronous"));
        Assert.AreEqual(1, _steps.Count(s => s.GetAttributeValue<string>("name") == "PostDocumentUpdate"));
    }
}
