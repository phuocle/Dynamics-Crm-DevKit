using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Tasks;

[TestClass]
[DoNotParallelize]
public sealed class TaskServerDataProviderCoverageTests
{
    private static readonly BindingFlags InstancePrivate = BindingFlags.NonPublic | BindingFlags.Instance;
    private IOrganizationServiceAsync2 _service = null!;
    private string _tempDir = null!;
    private bool _dataSourceExistsInMetadata = false;
    private RetrieveEntityResponse _metadata = null!;
    private readonly List<OrganizationRequest> _requests = new();
    private static readonly string[] Messages = ["Retrieve", "RetrieveMultiple", "Create", "Update", "Delete",
        "Upsert", "CreateMultiple", "UpdateMultiple", "DeleteMultiple", "UpsertMultiple"];

    [TestInitialize]
    public void Setup()
    {
        _requests.Clear();
        _metadata = TestMetadata.DataProvider();
        _service = A.Fake<IOrganizationServiceAsync2>();
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit_tsrv_dp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dataSourceExistsInMetadata = false;

        A.CallTo(() => _service.ExecuteAsync(A<OrganizationRequest>.Ignored))
            .ReturnsLazily(call =>
            {
                var req = (OrganizationRequest)call.Arguments[0];
                _requests.Add(req);
                if (req is RetrieveEntityRequest { LogicalName: "entitydataprovider" })
                    return Task.FromResult<OrganizationResponse>(_metadata);
                if (req is RetrieveMetadataChangesRequest)
                {
                    var changes = new RetrieveMetadataChangesResponse();
                    var collection = new EntityMetadataCollection();
                    if (_dataSourceExistsInMetadata)
                    {
                        var meta = new EntityMetadata { LogicalName = "dev_source" };
                        collection.Add(meta);
                    }
                    changes.Results["EntityMetadata"] = collection;
                    return Task.FromResult<OrganizationResponse>(changes);
                }
                if (req is RetrieveVersionRequest)
                {
                    var ver = new RetrieveVersionResponse();
                    ver.Results["Version"] = "9.2.0.0";
                    return Task.FromResult<OrganizationResponse>(ver);
                }
                if (req is CreateRequest)
                {
                    var createResp = new CreateResponse();
                    createResp.Results["id"] = Guid.NewGuid();
                    return Task.FromResult<OrganizationResponse>(createResp);
                }
                return Task.FromResult(new OrganizationResponse());
            });
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private TaskServer CreateTask(string solution = "devkit")
    {
        var json = new Json
        {
            servers = [new JsonServer { profile = "DEV", solution = solution }]
        };
        var args = new CommandLineArgs
        {
            Type = nameof(CliType.servers),
            Profile = "DEV"
        };
        return new TaskServer(args, json)
        {
            CurrentDirectory = _tempDir,
            OrgServiceAsync = _service,
            SolutionPrefix = "dev_",
            SolutionId = Guid.NewGuid()
        };
    }

    [TestMethod]
    public async Task IsValidDataProviderAsync_ValidationLadder()
    {
        var task = CreateTask("devkit");
        var isValidMethod = typeof(TaskServer).GetMethod("IsValidDataProviderAsync", InstancePrivate);
        Assert.IsNotNull(isValidMethod);

        // 1. Data source not exist in metadata
        _dataSourceExistsInMetadata = false;
        var events = new List<DataProviderEvent>();
        var r1 = await (Task<bool>)isValidMethod.Invoke(task, [events, "dev_source"])!;
        Assert.IsFalse(r1);

        // Setup data source exists in metadata
        _dataSourceExistsInMetadata = true;

        // 2. Multiple Retrieve events
        var multiRetrieve = new List<DataProviderEvent>
        {
            new() { Message = "Retrieve", DataSource = "dev_source" },
            new() { Message = "Retrieve", DataSource = "dev_source" }
        };
        var r2 = await (Task<bool>)isValidMethod.Invoke(task, [multiRetrieve, "dev_source"])!;
        Assert.IsFalse(r2);

        // 3. Multiple RetrieveMultiple events
        var multiRetrieveMultiple = new List<DataProviderEvent>
        {
            new() { Message = "RetrieveMultiple", DataSource = "dev_source" },
            new() { Message = "RetrieveMultiple", DataSource = "dev_source" }
        };
        var r3 = await (Task<bool>)isValidMethod.Invoke(task, [multiRetrieveMultiple, "dev_source"])!;
        Assert.IsFalse(r3);

        // 4. Valid single Retrieve and single RetrieveMultiple
        var validEvents = new List<DataProviderEvent>
        {
            new() { Message = "Retrieve", DataSource = "dev_source", PluginTypeId = Guid.NewGuid() },
            new() { Message = "RetrieveMultiple", DataSource = "dev_source", PluginTypeId = Guid.NewGuid() }
        };
        var r4 = await (Task<bool>)isValidMethod.Invoke(task, [validEvents, "dev_source"])!;
        Assert.IsTrue(r4);
    }

    [TestMethod]
    public async Task RegisterDataProviderAsync_CreatesTenDistinctHandlers()
    {
        var task = CreateTask();
        var events = Events(Messages);
        A.CallTo(() => _service.RetrieveMultipleAsync(A<QueryBase>.Ignored)).Returns(new EntityCollection());

        await RegisterAsync(task, events);

        var request = _requests.OfType<CreateRequest>().Single();
        Assert.AreEqual("devkit", request.Parameters["SolutionUniqueName"]);
        Assert.AreEqual("entitydataprovider", request.Target.LogicalName);
        foreach (var item in events)
            Assert.AreEqual(item.PluginTypeId, request.Target.GetAttributeValue<Guid>(item.Message.ToLowerInvariant() + "plugin"), item.Message);
    }

    private static List<DataProviderEvent> Events(params string[] messages) =>
        messages.Select(message => new DataProviderEvent
        {
            Message = message, DataSource = "dev_source", PluginTypeId = Guid.NewGuid()
        }).ToList();

    private static Task RegisterAsync(TaskServer task, List<DataProviderEvent> events) =>
        (Task)typeof(TaskServer).GetMethod("RegisterDataProviderAsync", InstancePrivate)!.Invoke(task, [events, "dev_source"])!;

    private static Task<bool> ValidateAsync(TaskServer task, List<DataProviderEvent> events) =>
        (Task<bool>)typeof(TaskServer).GetMethod("IsValidDataProviderAsync", InstancePrivate)!.Invoke(task, [events, "dev_source"])!;

    [TestMethod]
    public async Task DeployManagedIdentityAsync_CreatesWhenNotFound_AndSkipsWhenFound()
    {
        var task = CreateTask("devkit");
        var deployMiMethod = typeof(TaskServer).GetMethod("DeployManagedIdentityAsync", InstancePrivate);
        Assert.IsNotNull(deployMiMethod);

        var tenantId = Guid.NewGuid();
        var appId = Guid.NewGuid();

        // 1. Not found -> creates
        A.CallTo(() => _service.RetrieveMultipleAsync(A<QueryBase>.Ignored))
            .Returns(Task.FromResult(new EntityCollection()));

        var resTask = (Task<(Guid ManagedIdentityId, Guid ApplicationId)>)deployMiMethod.Invoke(task, [
            "MyAssembly",
            tenantId,
            appId.ToString()
        ])!;
        var (miId, outAppId) = await resTask;
        Assert.AreNotEqual(Guid.Empty, miId);
        Assert.AreEqual(appId, outAppId);

        // 2. Found in Dataverse -> DO_NOTHING
        var existingMi = new Entity("managedidentity", Guid.NewGuid());
        A.CallTo(() => _service.RetrieveMultipleAsync(A<QueryBase>.Ignored))
            .Returns(Task.FromResult(new EntityCollection([existingMi])));

        var task2 = CreateTask("devkit");
        var resTask2 = (Task<(Guid ManagedIdentityId, Guid ApplicationId)>)deployMiMethod.Invoke(task2, [
            "MyAssembly",
            tenantId,
            appId.ToString()
        ])!;
        var (miId2, outAppId2) = await resTask2;
        Assert.AreEqual(existingMi.Id, miId2);
        Assert.AreEqual(appId, outAppId2);
    }

    [TestMethod]
    public async Task IsValidDataProviderAsync_SeparatesUpdateAndUpdateMultiple_RejectsRealDuplicates()
    {
        _dataSourceExistsInMetadata = true;
        var task = CreateTask();
        Assert.IsTrue(await ValidateAsync(task, Events(Messages)));
        foreach (var message in Messages)
            Assert.IsFalse(await ValidateAsync(task, Events(message, message.ToLowerInvariant())), message);
        Assert.IsFalse(await ValidateAsync(task, Events("OnExternalUpdated")));
        Assert.IsFalse(await ValidateAsync(task, Events("")));
        Assert.AreEqual(1, _requests.OfType<RetrieveEntityRequest>().Count());
    }

    [TestMethod]
    public async Task RegisterDataProviderAsync_UpdatesOnlyChangedColumn_ThenSkipsAndPreservesOtherHandlers()
    {
        var task = CreateTask();
        var existing = new Entity("entitydataprovider", Guid.NewGuid());
        foreach (var message in Messages)
            existing[message.ToLowerInvariant() + "plugin"] = Guid.NewGuid();
        existing["entitydataproviderid"] = existing.Id;
        var events = Events("UpdateMultiple");
        A.CallTo(() => _service.RetrieveMultipleAsync(A<QueryBase>.Ignored)).Returns(new EntityCollection([existing]));

        await RegisterAsync(task, events);
        var request = _requests.OfType<UpdateRequest>().Single();
        Assert.AreEqual("devkit", request.Parameters["SolutionUniqueName"]);
        var update = request.Target;
        Assert.AreEqual(existing.Id, update.Id);
        Assert.AreEqual(events[0].PluginTypeId, update.GetAttributeValue<Guid>("updatemultipleplugin"));
        CollectionAssert.AreEquivalent(new[] { "updatemultipleplugin" },
            update.Attributes.Keys.Where(key => key.EndsWith("plugin")).ToArray());

        existing["updatemultipleplugin"] = events[0].PluginTypeId;
        await RegisterAsync(task, events);
        Assert.AreEqual(1, _requests.OfType<UpdateRequest>().Count());
        Assert.AreEqual(0, _requests.OfType<CreateRequest>().Count());
    }

    [TestMethod]
    public async Task LegacyProject_DeploysFiveEventsWithoutResettingExistingExtendedHandlers()
    {
        var task = CreateTask();
        var existing = new Entity("entitydataprovider", Guid.NewGuid());
        foreach (var message in Messages)
            existing[message.ToLowerInvariant() + "plugin"] = Guid.NewGuid();
        A.CallTo(() => _service.RetrieveMultipleAsync(A<QueryBase>.Ignored)).Returns(new EntityCollection([existing]));
        var events = Events("Retrieve", "RetrieveMultiple", "Create", "Update", "Delete");

        await RegisterAsync(task, events);

        var target = _requests.OfType<UpdateRequest>().Single().Target;
        Assert.AreEqual(5, target.Attributes.Keys.Count(k => k.EndsWith("plugin")));
        foreach (var handler in events)
            Assert.AreEqual(handler.PluginTypeId, target[handler.Message.ToLowerInvariant() + "plugin"]);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RegisterDataProviderAsync_RejectsColumnNotWritableForOperation(bool create)
    {
        var task = CreateTask();
        var column = _metadata.EntityMetadata.Attributes.Single(a => a.LogicalName == "upsertplugin");
        TestMetadata.Set(column, create ? nameof(AttributeMetadata.IsValidForCreate) : nameof(AttributeMetadata.IsValidForUpdate), false);
        var rows = new EntityCollection();
        if (!create) rows.Entities.Add(new Entity("entitydataprovider", Guid.NewGuid()));
        A.CallTo(() => _service.RetrieveMultipleAsync(A<QueryBase>.Ignored)).Returns(rows);

        var error = await Assert.ThrowsExactlyAsync<DevKitDeploymentException>(() => RegisterAsync(task, Events("Upsert")));

        StringAssert.Contains(error.Message, "upsertplugin");
        Assert.IsFalse(_requests.Any(r => r is CreateRequest or UpdateRequest));
    }

    [TestMethod]
    public async Task LegacyOrganization_OnlyQueriesAndCreatesSupportedColumns()
    {
        _metadata = TestMetadata.DataProvider("retrieveplugin", "retrievemultipleplugin", "createplugin", "updateplugin", "deleteplugin");
        _dataSourceExistsInMetadata = true;
        var task = CreateTask();
        Assert.IsFalse(await ValidateAsync(task, Events("Upsert")));
        Assert.IsFalse(await ValidateAsync(task, Events("UpdateMultiple")));
        var events = Events("Retrieve");
        Assert.IsTrue(await ValidateAsync(task, events));
        string? fetch = null;
        A.CallTo(() => _service.RetrieveMultipleAsync(A<QueryBase>.Ignored)).ReturnsLazily((QueryBase query) =>
        {
            fetch = ((FetchExpression)query).Query;
            return Task.FromResult(new EntityCollection());
        });
        await RegisterAsync(task, events);

        var target = _requests.OfType<CreateRequest>().Single().Target;
        Assert.AreEqual(events[0].PluginTypeId, target["retrieveplugin"]);
        Assert.AreEqual(new Guid("c1919979-0021-4f11-a587-a8f904bdfdf9"), target["updateplugin"]);
        Assert.AreEqual(5, target.Attributes.Keys.Count(key => key.EndsWith("plugin")));
        Assert.IsNotNull(fetch);
        StringAssert.Contains(fetch, "updateplugin");
        Assert.IsFalse(fetch.Contains("updatemultipleplugin"));
        Assert.IsFalse(fetch.Contains("upsertplugin"));
    }
}
