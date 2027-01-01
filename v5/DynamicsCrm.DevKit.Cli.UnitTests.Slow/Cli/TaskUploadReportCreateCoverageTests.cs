using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli;

[TestClass]
public sealed class TaskUploadReportCreateCoverageTests
{
    private const string ValidRdl =
        """<?xml version="1.0" encoding="utf-8"?><Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition"><DataSets /></Report>""";

    private string _root = null!;
    private IOrganizationServiceAsync2 _service = null!;
    private EntityCollection _reportRows = new();
    private EntityCollection _solutionRows = new();
    private EntityCollection _solutionComponentRows = new();
    private readonly List<Entity> _created = new();
    private readonly List<OrganizationRequest> _executed = new();
    private Guid _nextCreatedId;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "DevKitCli_TaskUploadReportCreate", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _reportRows = new EntityCollection();
        _solutionRows = new EntityCollection();
        _solutionComponentRows = new EntityCollection();
        _created.Clear();
        _executed.Clear();
        _nextCreatedId = Guid.NewGuid();

        _service = A.Fake<IOrganizationServiceAsync2>();
        A.CallTo(() => _service.RetrieveMultipleAsync(A<QueryBase>.Ignored))
            .ReturnsLazily(call => Task.FromResult(OnRetrieve((QueryBase)call.Arguments[0])));
        A.CallTo(() => _service.CreateAsync(A<Entity>.Ignored))
            .ReturnsLazily(call =>
            {
                _created.Add((Entity)call.Arguments[0]);
                return Task.FromResult(_nextCreatedId);
            });
        A.CallTo(() => _service.ExecuteAsync(A<OrganizationRequest>.Ignored))
            .ReturnsLazily(call =>
            {
                var request = (OrganizationRequest)call.Arguments[0];
                _executed.Add(request);
                if (request is CreateRequest createRequest)
                {
                    _created.Add(createRequest.Target);
                    return Task.FromResult<OrganizationResponse>(new CreateResponse { Results = { ["id"] = _nextCreatedId } });
                }
                return Task.FromResult(new OrganizationResponse());
            });
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private EntityCollection OnRetrieve(QueryBase query)
    {
        var fetch = (query as FetchExpression)?.Query ?? string.Empty;
        if (fetch.Contains("<entity name='solutioncomponent'>")) return _solutionComponentRows;
        if (fetch.Contains("<entity name='solution'>")) return _solutionRows;
        if (fetch.Contains("<entity name='report'>")) return _reportRows;
        return new EntityCollection();
    }

    private async Task<string> WriteFileAsync(string fileName, string content)
    {
        var file = Path.Combine(_root, fileName);
        await File.WriteAllTextAsync(file, content);
        return file;
    }

    [TestMethod]
    public async Task RunAsync_UploadMissingTarget_SetsIsOkFalseWithActionableHint()
    {
        var file = await WriteFileAsync("MCP Delete Fixture Report 20261209.rdl", ValidRdl);
        _reportRows = new EntityCollection();

        var task = new TaskUploadReport(
            new CommandLineArgs { File = file, Report = "MCP Delete Fixture Report 20261209", Language = "1033" },
            new JsonUploadReport())
        {
            CurrentDirectory = _root,
            OrgServiceAsync = _service
        };

        await task.RunAsync();

        Assert.IsFalse(task.IsOk);
        StringAssert.Contains(task.ErrorMessage, "found 0 report");
        StringAssert.Contains(task.ErrorMessage, "--create");
        StringAssert.Contains(task.ErrorMessage, "--reportid");
    }

    [TestMethod]
    public async Task RunAsync_InvalidRdlXml_FailsBeforeDataverse()
    {
        var malformed = await WriteFileAsync("Broken.rdl", "<Report><unclosed>");
        var task1 = new TaskUploadReport(
            new CommandLineArgs { File = malformed, CreateReport = true },
            new JsonUploadReport())
        {
            CurrentDirectory = _root,
            OrgServiceAsync = _service
        };
        await task1.RunAsync();
        Assert.IsFalse(task1.IsOk);
        StringAssert.Contains(task1.ErrorMessage, "not well-formed XML");

        var wrongRoot = await WriteFileAsync("WrongRoot.rdl", "<NotAReport />");
        var task2 = new TaskUploadReport(
            new CommandLineArgs { File = wrongRoot, CreateReport = true },
            new JsonUploadReport())
        {
            CurrentDirectory = _root,
            OrgServiceAsync = _service
        };
        await task2.RunAsync();
        Assert.IsFalse(task2.IsOk);
        StringAssert.Contains(task2.ErrorMessage, "root element must be <Report>");

        A.CallTo(() => _service.CreateAsync(A<Entity>.Ignored)).MustNotHaveHappened();
    }

    [TestMethod]
    public async Task RunAsync_CreateDuplicateInSameLocale_FailsWithoutCreating()
    {
        var file = await WriteFileAsync("Fixture.rdl", ValidRdl);
        var existingId = Guid.NewGuid();
        _reportRows = new EntityCollection(new List<Entity>
        {
            new("report", existingId)
            {
                ["name"] = "Fixture",
                ["filename"] = "Fixture.rdl",
                ["languagecode"] = 1033,
                ["ismanaged"] = false
            }
        });

        var task = new TaskUploadReport(
            new CommandLineArgs { File = file, Report = "Fixture", Language = "1033", CreateReport = true },
            new JsonUploadReport())
        {
            CurrentDirectory = _root,
            OrgServiceAsync = _service
        };

        await task.RunAsync();

        Assert.IsFalse(task.IsOk);
        StringAssert.Contains(task.ErrorMessage, "already exists");
        StringAssert.Contains(task.ErrorMessage, existingId.ToString("D"));
        StringAssert.Contains(task.ErrorMessage, "--reportid");
        Assert.AreEqual(0, _created.Count);
    }

    [TestMethod]
    public async Task RunAsync_CreateWithManagedOrMissingSolution_FailsBeforeCreating()
    {
        var file = await WriteFileAsync("Fixture.rdl", ValidRdl);

        // Missing solution
        _solutionRows = new EntityCollection();
        var missingSolTask = new TaskUploadReport(
            new CommandLineArgs { File = file, CreateReport = true, Solution = "missing_sol" },
            new JsonUploadReport())
        {
            CurrentDirectory = _root,
            OrgServiceAsync = _service
        };
        await missingSolTask.RunAsync();
        Assert.IsFalse(missingSolTask.IsOk);
        StringAssert.Contains(missingSolTask.ErrorMessage, "was not found");

        // Managed solution
        _solutionRows = new EntityCollection(new List<Entity>
        {
            new("solution", Guid.NewGuid()) { ["uniquename"] = "managed_sol", ["ismanaged"] = true }
        });
        var managedSolTask = new TaskUploadReport(
            new CommandLineArgs { File = file, CreateReport = true, Solution = "managed_sol" },
            new JsonUploadReport())
        {
            CurrentDirectory = _root,
            OrgServiceAsync = _service
        };
        await managedSolTask.RunAsync();
        Assert.IsFalse(managedSolTask.IsOk);
        StringAssert.Contains(managedSolTask.ErrorMessage, "is managed");

        Assert.AreEqual(0, _created.Count);
    }

    [TestMethod]
    public async Task RunAsync_CreateIntoUnmanagedSolution_CreatesAddsVerifiesAndSavesMapping()
    {
        var file = await WriteFileAsync("MCP Delete Fixture Report 20261209.rdl", ValidRdl);
        _solutionRows = new EntityCollection(new List<Entity>
        {
            new("solution", Guid.NewGuid()) { ["uniquename"] = "abiz_mcp_delete_test_20261208", ["ismanaged"] = false }
        });
        _solutionComponentRows = new EntityCollection(new List<Entity>
        {
            new("solutioncomponent", Guid.NewGuid())
        });

        var task = new TaskUploadReport(
            new CommandLineArgs
            {
                File = file,
                Report = "MCP Delete Fixture Report 20261209",
                Language = "1033",
                CreateReport = true,
                Solution = "abiz_mcp_delete_test_20261208"
            },
            new JsonUploadReport())
        {
            CurrentDirectory = _root,
            OrgServiceAsync = _service
        };

        await task.RunAsync();

        Assert.IsTrue(task.IsOk, task.ErrorMessage);
        Assert.AreEqual(_nextCreatedId, task.CreatedReportId);
        Assert.AreEqual(1, _created.Count);
        var created = _created[0];
        Assert.AreEqual("report", created.LogicalName);
        Assert.AreEqual("MCP Delete Fixture Report 20261209", created["name"]);
        Assert.AreEqual("MCP Delete Fixture Report 20261209.rdl", created["filename"]);
        Assert.AreEqual(1, ((OptionSetValue)created["reporttypecode"]).Value);
        Assert.AreEqual(1033, (int)created["languagecode"]);

        // Solution-scoped create goes through a single CreateRequest carrying SolutionUniqueName;
        // membership is then verified, so no separate AddSolutionComponent call is needed.
        var createReq = _executed.OfType<CreateRequest>().Single();
        Assert.AreEqual("abiz_mcp_delete_test_20261208", createReq.Parameters["SolutionUniqueName"]);
        Assert.AreEqual(0, _executed.OfType<AddSolutionComponentRequest>().Count());

        var configPath = Path.Combine(_root, Const.DynamicsCrmDevKitConfigJson);
        Assert.IsTrue(File.Exists(configPath));
        var config = JsonHelper.Deserialize<ConfigJson>(await FileHelper.ReadAllTextAsync(configPath));
        Assert.AreEqual(_nextCreatedId, config.Reports.Single().ReportId);
    }

    [TestMethod]
    public async Task RunAsync_CreateSolutionMembershipVerificationFails_SetsIsOkFalseAndReportsCreatedId()
    {
        var file = await WriteFileAsync("Fixture.rdl", ValidRdl);
        _solutionRows = new EntityCollection(new List<Entity>
        {
            new("solution", Guid.NewGuid()) { ["uniquename"] = "test_sol", ["ismanaged"] = false }
        });
        _solutionComponentRows = new EntityCollection(); // membership check returns empty

        var task = new TaskUploadReport(
            new CommandLineArgs { File = file, Report = "Fixture", Language = "1033", CreateReport = true, Solution = "test_sol" },
            new JsonUploadReport())
        {
            CurrentDirectory = _root,
            OrgServiceAsync = _service
        };

        await task.RunAsync();

        Assert.IsFalse(task.IsOk);
        Assert.AreEqual(_nextCreatedId, task.CreatedReportId);
        StringAssert.Contains(task.ErrorMessage, _nextCreatedId.ToString("D"));
        StringAssert.Contains(task.ErrorMessage, "could not be verified");
    }
}
