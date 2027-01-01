using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli;

/// <summary>
/// Offline unit tests for DEVKIT-PCF-001 ('devkit pcf'):
/// - L308.1: build, package, deploy, manifest/version validation, spaces in paths via ArgumentList,
///   missing toolchain handling, build failure blocking downstream package/deploy, log redaction, dry-run preview.
/// - L308.2: customcontrol remove with ismanaged guard, RetrieveDependenciesForDeleteRequest (ComponentType=66),
///   form/grid/view reference checks, customcontrolresource child checks, dry-run 0 writes, and DeleteRequest execution.
/// </summary>
[TestClass]
public sealed class TaskPacSolutionPackagerOfflineTests_PcfStep10
{
    private string _root = null!;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "DevKitCli_PcfStep10", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private string CreateSamplePcfProject(
        string folderName = "Example Control",
        string ns = "Contoso",
        string constructor = "ExampleControl",
        string version = "1.2.3",
        bool includeLockfile = true,
        bool includePackageJson = true,
        bool includeManifest = true)
    {
        var projectDir = Path.Combine(_root, folderName);
        Directory.CreateDirectory(projectDir);

        if (includePackageJson)
        {
            File.WriteAllText(Path.Combine(projectDir, "package.json"),
                """{"name":"example-control","version":"1.2.3","scripts":{"build":"pcf-scripts build"}}""");
        }

        if (includeLockfile)
        {
            File.WriteAllText(Path.Combine(projectDir, "package-lock.json"),
                """{"name":"example-control","lockfileVersion":3}""");
        }

        if (includeManifest)
        {
            var controlDir = Path.Combine(projectDir, constructor);
            Directory.CreateDirectory(controlDir);
            File.WriteAllText(Path.Combine(controlDir, "ControlManifest.Input.xml"),
                $"""
                <?xml version="1.0" encoding="utf-8" ?>
                <manifest>
                  <control namespace="{ns}" constructor="{constructor}" version="{version}" display-name-key="Example_Display" description-key="Example_Desc" control-type="standard">
                    <property name="sampleProperty" display-name-key="Property_Display" of-type="SingleLine.Text" usage="bound" required="true" />
                  </control>
                </manifest>
                """);
        }

        return projectDir;
    }

    private sealed class RecordingProcessRunner : IPcfProcessRunner
    {
        private readonly Func<ProcessStartInfo, PcfProcessResult> _handler;
        public List<ProcessStartInfo> Invocations { get; } = new();

        public RecordingProcessRunner(Func<ProcessStartInfo, PcfProcessResult> handler)
        {
            _handler = handler;
        }

        public Task<PcfProcessResult> RunAsync(ProcessStartInfo startInfo, System.Threading.CancellationToken cancellationToken = default)
        {
            Invocations.Add(startInfo);
            return Task.FromResult(_handler(startInfo));
        }
    }

    private sealed class FakeCustomControlOrgService : IOrganizationService
    {
        public Dictionary<string, List<Entity>> EntitiesByLogicalName { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<Entity> DependencyEntities { get; } = new();
        public List<OrganizationRequest> ExecutedRequests { get; } = new();
        public List<QueryExpression> ExecutedQueries { get; } = new();
        public int WriteCount { get; private set; }

        public void Seed(params Entity[] entities)
        {
            foreach (var entity in entities)
            {
                if (!EntitiesByLogicalName.TryGetValue(entity.LogicalName, out var list))
                {
                    list = new List<Entity>();
                    EntitiesByLogicalName[entity.LogicalName] = list;
                }
                list.Add(entity);
            }
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var qe = query as QueryExpression ?? throw new NotSupportedException("Expected QueryExpression.");
            ExecutedQueries.Add(qe);

            if (!EntitiesByLogicalName.TryGetValue(qe.EntityName, out var list))
            {
                return new EntityCollection();
            }

            var matched = list.Where(e => MatchesFilter(e, qe.Criteria)).ToList();
            return new EntityCollection(matched);
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            ExecutedRequests.Add(request);

            if (request is RetrieveDependenciesForDeleteRequest)
            {
                var response = new RetrieveDependenciesForDeleteResponse();
                response.Results["EntityCollection"] = new EntityCollection(DependencyEntities);
                return response;
            }

            if (request is DeleteRequest)
            {
                WriteCount++;
                return new DeleteResponse();
            }

            WriteCount++;
            return new OrganizationResponse();
        }

        public Guid Create(Entity entity) { WriteCount++; return Guid.NewGuid(); }
        public void Update(Entity entity) { WriteCount++; }
        public void Delete(string entityName, Guid id) { WriteCount++; }
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotImplementedException();
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { WriteCount++; }
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { WriteCount++; }

        private static bool MatchesFilter(Entity entity, FilterExpression filter)
        {
            if (filter == null || filter.Conditions.Count == 0) return true;

            foreach (var cond in filter.Conditions)
            {
                if (cond.Operator == ConditionOperator.Equal && cond.Values.Count > 0)
                {
                    var expected = cond.Values[0];
                    if (cond.AttributeName.Equals("customcontrolid", StringComparison.OrdinalIgnoreCase))
                    {
                        var actualId = entity.Contains("customcontrolid")
                            ? entity.GetAttributeValue<Guid>("customcontrolid")
                            : entity.Id;
                        if (!Equals(actualId, expected)) return false;
                    }
                    else
                    {
                        var actual = entity.Contains(cond.AttributeName) ? entity[cond.AttributeName] : null;
                        if (actual is string sActual && expected is string sExpected)
                        {
                            if (!sActual.Equals(sExpected, StringComparison.OrdinalIgnoreCase)) return false;
                        }
                        else if (!Equals(actual, expected))
                        {
                            return false;
                        }
                    }
                }
                else if (cond.Operator == ConditionOperator.Like && cond.Values.Count > 0)
                {
                    var pattern = (cond.Values[0]?.ToString() ?? string.Empty).Trim('%');
                    var actual = entity.GetAttributeValue<string>(cond.AttributeName) ?? string.Empty;
                    if (!actual.Contains(pattern, StringComparison.OrdinalIgnoreCase)) return false;
                }
            }

            return true;
        }
    }

    // -------------------------------------------------------------------------
    // L308.1: Validation, Paths with Spaces, Toolchain, Build Gate, Redaction
    // -------------------------------------------------------------------------

    [TestMethod]
    public async Task L308_1_Build_InvalidManifestVersion_IsBlockedWithZeroProcesses()
    {
        var projectDir = CreateSamplePcfProject(version: "1.0");
        var runner = new RecordingProcessRunner(_ => new PcfProcessResult(0, "ok", ""));
        var task = new TaskPcf(runner);

        var result = await task.BuildAsync(new PcfTaskOptions
        {
            Action = "build",
            ProjectPath = projectDir,
            Configuration = "Release"
        });

        Assert.IsFalse(result.Success);
        Assert.AreEqual(ExitCodes.ValidationError, result.ExitCode);
        Assert.IsTrue(result.Message.Contains("x.y.z", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(0, runner.Invocations.Count, "Invalid manifest must block before spawning any process.");
    }

    [TestMethod]
    public async Task L308_1_Build_MissingPackageJsonOrManifest_IsBlocked()
    {
        var noPkgDir = CreateSamplePcfProject(folderName: "NoPkg", includePackageJson: false);
        var noManifestDir = CreateSamplePcfProject(folderName: "NoManifest", includeManifest: false);
        var runner = new RecordingProcessRunner(_ => new PcfProcessResult(0, "ok", ""));
        var task = new TaskPcf(runner);

        var r1 = await task.BuildAsync(new PcfTaskOptions { Action = "build", ProjectPath = noPkgDir });
        var r2 = await task.BuildAsync(new PcfTaskOptions { Action = "build", ProjectPath = noManifestDir });

        Assert.IsFalse(r1.Success);
        Assert.IsTrue(r1.Message.Contains("package.json", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(r2.Success);
        Assert.IsTrue(r2.Message.Contains("ControlManifest.Input.xml", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(0, runner.Invocations.Count);
    }

    [TestMethod]
    public async Task L308_1_Build_MissingNpmToolchain_FailsWithoutAutoInstall()
    {
        var projectDir = CreateSamplePcfProject();
        var runner = new RecordingProcessRunner(psi =>
            psi.FileName.Equals("npm", StringComparison.OrdinalIgnoreCase)
                ? new PcfProcessResult(-1, "", "Executable 'npm' not found")
                : new PcfProcessResult(0, "ok", ""));

        var task = new TaskPcf(runner);
        var result = await task.BuildAsync(new PcfTaskOptions { Action = "build", ProjectPath = projectDir });

        Assert.IsFalse(result.Success);
        Assert.AreEqual("MissingToolchain", result.BlockedReason);
        Assert.AreEqual(ExitCodes.ConfigurationError, result.ExitCode);
        Assert.AreEqual(1, runner.Invocations.Count, "Only the npm version probe should run; never auto-install.");
        Assert.IsFalse(runner.Invocations.Any(i => i.ArgumentList.Contains("install")));
    }

    [TestMethod]
    public async Task L308_1_Package_MissingPacToolchain_FailsWithoutMutatingCalls()
    {
        var projectDir = CreateSamplePcfProject();
        var runner = new RecordingProcessRunner(psi =>
            psi.FileName.Equals("pac", StringComparison.OrdinalIgnoreCase)
                ? new PcfProcessResult(-1, "", "Executable 'pac' not found")
                : new PcfProcessResult(0, "10.0.0", ""));

        var task = new TaskPcf(runner);
        var result = await task.PackageAsync(new PcfTaskOptions { Action = "package", ProjectPath = projectDir });

        Assert.IsFalse(result.Success);
        Assert.AreEqual("MissingToolchain", result.BlockedReason);
        Assert.AreEqual(ExitCodes.ConfigurationError, result.ExitCode);
        Assert.IsFalse(runner.Invocations.Any(i => i.ArgumentList.Contains("ci") || i.ArgumentList.Contains("build")),
            "Missing pac toolchain must fail before running mutating build/package steps.");
    }

    [TestMethod]
    public async Task L308_1_Deploy_BuildExit1_BlocksPackageAndDeploy_AndRedactsSecrets()
    {
        // Matches spec example: project=./Example Control, configuration=Release, build exit=1
        // -> redacted error log, 0 package calls, 0 deploy calls.
        var projectDir = CreateSamplePcfProject(folderName: "Example Control");
        var solutionDir = Path.Combine(_root, "My Solution Dir");
        Directory.CreateDirectory(solutionDir);

        var rawJwt = "eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ1c2VyMTIzNDUifQ.c2lnbmF0dXJlMTIzNDU";
        var runner = new RecordingProcessRunner(psi =>
        {
            if (psi.FileName == "npm" && psi.ArgumentList.Contains("build"))
            {
                return new PcfProcessResult(
                    1,
                    "",
                    $"Build error: Authorization: Bearer {rawJwt}; ClientSecret=SuperSecretValue99; _authToken=npm_secret_abc");
            }
            return new PcfProcessResult(0, "ok", "");
        });

        var task = new TaskPcf(runner);
        var result = await task.DeployAsync(new PcfTaskOptions
        {
            Action = "deploy",
            ProjectPath = projectDir,
            SolutionPath = solutionDir,
            Configuration = "Release",
            EnvironmentUrl = "https://example.crm.dynamics.com"
        });

        Assert.IsFalse(result.Success);
        Assert.AreEqual(1, result.ExitCode);
        Assert.AreEqual("BuildFailed", result.BlockedReason);

        // Verify 0 downstream package/deploy calls
        Assert.IsFalse(runner.Invocations.Any(i => i.FileName == "pac" && i.ArgumentList.Contains("add-reference")),
            "Build exit=1 must block pac solution add-reference.");
        Assert.IsFalse(runner.Invocations.Any(i => i.FileName == "dotnet"),
            "Build exit=1 must block dotnet build.");
        Assert.IsFalse(runner.Invocations.Any(i => i.FileName == "pac" && i.ArgumentList.Contains("import")),
            "Build exit=1 must block pac solution import.");
        Assert.IsFalse(runner.Invocations.Any(i => i.FileName == "pac" && i.ArgumentList.Contains("push")),
            "Build exit=1 must block pac pcf push.");

        // Verify secrets are redacted in both message and captured logs
        var combinedOutput = result.Message + "\n" + string.Join("\n", result.Logs);
        Assert.IsFalse(combinedOutput.Contains(rawJwt), "Raw JWT must be redacted.");
        Assert.IsFalse(combinedOutput.Contains("SuperSecretValue99"), "Raw ClientSecret must be redacted.");
        Assert.IsFalse(combinedOutput.Contains("npm_secret_abc"), "Raw npm auth token must be redacted.");
        Assert.IsTrue(combinedOutput.Contains("***REDACTED***"), "Redaction marker should appear.");

        // Verify paths with spaces used ArgumentList (never raw Arguments string)
        foreach (var inv in runner.Invocations)
        {
            Assert.IsTrue(string.IsNullOrEmpty(inv.Arguments), "ProcessStartInfo.Arguments must stay empty; use ArgumentList.");
        }
    }

    [TestMethod]
    public async Task L308_1_PackageAndDeploy_PathsWithSpaces_UsesArgumentListAndReadsManifestMetadata()
    {
        var projectDir = CreateSamplePcfProject(folderName: "Example Control", ns: "Contoso", constructor: "GridWidget", version: "2.3.4");
        var solutionDir = Path.Combine(_root, "My Solution Folder");
        var binRelease = Path.Combine(solutionDir, "bin", "Release");
        Directory.CreateDirectory(binRelease);
        var expectedZip = Path.Combine(binRelease, "MySolution.zip");
        File.WriteAllText(expectedZip, "fake-zip");

        var runner = new RecordingProcessRunner(_ => new PcfProcessResult(0, "ok", ""));
        var task = new TaskPcf(runner);

        var result = await task.DeployAsync(new PcfTaskOptions
        {
            Action = "deploy",
            ProjectPath = projectDir,
            SolutionPath = solutionDir,
            Configuration = "Release",
            EnvironmentUrl = "https://target.crm.dynamics.com"
        });

        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual(ExitCodes.Success, result.ExitCode);
        Assert.AreEqual("Contoso.GridWidget", result.ControlName);
        Assert.AreEqual("2.3.4", result.ControlVersion);
        Assert.IsNotNull(result.Manifest);
        Assert.AreEqual(expectedZip, result.ArtifactPath);

        // Verify ArgumentList preserved exact spaced paths and never used pac pcf push
        var addRef = runner.Invocations.Single(i => i.FileName == "pac" && i.ArgumentList.Contains("add-reference"));
        Assert.AreEqual(solutionDir, addRef.WorkingDirectory);
        Assert.IsTrue(addRef.ArgumentList.Contains(projectDir), "Spaced project path must be a single ArgumentList entry.");
        Assert.IsTrue(string.IsNullOrEmpty(addRef.Arguments));

        var importCall = runner.Invocations.Single(i => i.FileName == "pac" && i.ArgumentList.Contains("import"));
        Assert.IsTrue(importCall.ArgumentList.Contains(expectedZip));
        Assert.IsTrue(importCall.ArgumentList.Contains("https://target.crm.dynamics.com"));
        Assert.IsFalse(runner.Invocations.Any(i => i.ArgumentList.Contains("push")),
            "Default deploy must use pac solution import, not pac pcf push.");
    }

    [TestMethod]
    public async Task L308_1_Deploy_ExplicitPushDev_UsesPacPcfPushOnlyWhenRequested()
    {
        var projectDir = CreateSamplePcfProject(folderName: "Dev Control", ns: "Contoso", constructor: "DevControl", version: "1.0.0");
        var runner = new RecordingProcessRunner(_ => new PcfProcessResult(0, "pushed", ""));
        var task = new TaskPcf(runner);

        var result = await task.DeployAsync(new PcfTaskOptions
        {
            Action = "deploy",
            ProjectPath = projectDir,
            Configuration = "Debug",
            PushDev = true,
            PublisherPrefix = "contoso"
        });

        Assert.IsTrue(result.Success, result.Message);
        var pushCall = runner.Invocations.Single(i => i.FileName == "pac" && i.ArgumentList.Contains("push"));
        Assert.AreEqual(projectDir, pushCall.WorkingDirectory);
        CollectionAssert.AreEqual(new[] { "pcf", "push", "--publisher-prefix", "contoso" }, pushCall.ArgumentList.ToArray());
        Assert.IsFalse(runner.Invocations.Any(i => i.ArgumentList.Contains("import")));
    }

    [TestMethod]
    public async Task L308_1_DryRun_PreviewsCommandsWithZeroProcessExecutions()
    {
        var projectDir = CreateSamplePcfProject(folderName: "Example Control");
        var solutionDir = Path.Combine(_root, "Solution Preview");
        var runner = new RecordingProcessRunner(_ => throw new AssertFailedException("Dry-run must not execute any process."));
        var task = new TaskPcf(runner);

        var buildPreview = await task.BuildAsync(new PcfTaskOptions { Action = "build", ProjectPath = projectDir, DryRun = true });
        var pkgPreview = await task.PackageAsync(new PcfTaskOptions { Action = "package", ProjectPath = projectDir, SolutionPath = solutionDir, DryRun = true });
        var deployPreview = await task.DeployAsync(new PcfTaskOptions { Action = "deploy", ProjectPath = projectDir, SolutionPath = solutionDir, EnvironmentUrl = "https://dev.crm.dynamics.com", DryRun = true });

        Assert.IsTrue(buildPreview.Success && buildPreview.IsDryRun);
        Assert.IsTrue(pkgPreview.Success && pkgPreview.IsDryRun);
        Assert.IsTrue(deployPreview.Success && deployPreview.IsDryRun);
        Assert.AreEqual(0, runner.Invocations.Count);
        Assert.IsTrue(buildPreview.PlannedCommands.Any(c => c.Contains("npm ci")));
        Assert.IsTrue(pkgPreview.PlannedCommands.Any(c => c.Contains("pac solution add-reference")));
        Assert.IsTrue(deployPreview.PlannedCommands.Any(c => c.Contains("pac solution import")));
    }

    // -------------------------------------------------------------------------
    // L308.2: customcontrol remove (managed guard, dependencies, UI refs, dry-run, delete)
    // -------------------------------------------------------------------------

    [TestMethod]
    public async Task L308_2_Remove_ManagedCustomControl_BlockedWithZeroWritesAndSolutionGuidance()
    {
        var controlId = Guid.NewGuid();
        var orgService = new FakeCustomControlOrgService();
        orgService.Seed(new Entity("customcontrol", controlId)
        {
            ["customcontrolid"] = controlId,
            ["name"] = "Contoso.ManagedControl",
            ["version"] = "1.0.0",
            ["ismanaged"] = true
        });

        var task = new TaskPcf(orgService: orgService);
        var result = await task.RemoveAsync(new PcfTaskOptions
        {
            Action = "remove",
            ControlNameOrId = "Contoso.ManagedControl",
            DryRun = false
        });

        Assert.IsFalse(result.Success);
        Assert.AreEqual("ManagedControl", result.BlockedReason);
        Assert.AreEqual(true, result.IsManaged);
        Assert.IsFalse(result.Deleted);
        Assert.AreEqual(0, orgService.WriteCount, "Managed control block must perform 0 writes.");
        Assert.AreEqual(0, orgService.ExecutedRequests.Count, "Must not execute DeleteRequest or solution uninstall.");
        Assert.IsTrue(result.Message.Contains("solution", StringComparison.OrdinalIgnoreCase),
            "Should guide user to upgrade/uninstall owning managed solution.");
    }

    [TestMethod]
    public async Task L308_2_Remove_UnmanagedWithRetrieveDependenciesForDelete_BlockedWithZeroWrites()
    {
        var controlId = Guid.NewGuid();
        var depObjectId = Guid.NewGuid();
        var orgService = new FakeCustomControlOrgService();
        orgService.Seed(new Entity("customcontrol", controlId)
        {
            ["customcontrolid"] = controlId,
            ["name"] = "Contoso.BusyControl",
            ["version"] = "1.1.0",
            ["ismanaged"] = false
        });
        orgService.DependencyEntities.Add(new Entity("dependency", Guid.NewGuid())
        {
            ["dependentcomponentobjectid"] = depObjectId,
            ["dependentcomponenttype"] = new OptionSetValue(60), // SystemForm
            ["dependentcomponentname"] = "Account Main Form"
        });

        var task = new TaskPcf(orgService: orgService);
        var result = await task.RemoveAsync(new PcfTaskOptions
        {
            Action = "remove",
            ControlNameOrId = controlId.ToString(),
            DryRun = false
        });

        Assert.IsFalse(result.Success);
        Assert.AreEqual("DependenciesExist", result.BlockedReason);
        Assert.IsFalse(result.Deleted);
        Assert.AreEqual(0, orgService.WriteCount, "Dependencies > 0 must block delete with 0 writes.");

        var depReq = orgService.ExecutedRequests.OfType<RetrieveDependenciesForDeleteRequest>().Single();
        Assert.AreEqual(66, depReq.ComponentType);
        Assert.AreEqual(controlId, depReq.ObjectId);
        Assert.IsTrue(result.BlockingDependencies.Any(d => d.Source == "RetrieveDependenciesForDelete" && d.ObjectId == depObjectId.ToString()));
    }

    [TestMethod]
    public async Task L308_2_Remove_UnmanagedWithFormViewGridAndChildResources_BlockedWithZeroWrites()
    {
        var controlId = Guid.NewGuid();
        var orgService = new FakeCustomControlOrgService();
        orgService.Seed(
            new Entity("customcontrol", controlId)
            {
                ["customcontrolid"] = controlId,
                ["name"] = "Contoso.UsedControl",
                ["version"] = "2.0.0",
                ["ismanaged"] = false
            },
            new Entity("systemform", Guid.NewGuid())
            {
                ["name"] = "Account Main",
                ["objecttypecode"] = "account",
                ["formxml"] = "<form><controlDescriptions><controlDescription><customControl name='Contoso.UsedControl' /></controlDescription></controlDescriptions></form>"
            },
            new Entity("savedquery", Guid.NewGuid())
            {
                ["name"] = "Active Accounts",
                ["returnedtypecode"] = "account",
                ["layoutxml"] = "<grid><controlDescriptions><customControl name='Contoso.UsedControl' /></controlDescriptions></grid>"
            },
            new Entity("customcontroldefaultconfig", Guid.NewGuid())
            {
                ["primaryentitytypecode"] = "account",
                ["controldescriptionxml"] = "<controlDescriptions><customControl name='Contoso.UsedControl' /></controlDescriptions>"
            },
            new Entity("customcontrolresource", Guid.NewGuid())
            {
                ["customcontrolid"] = controlId,
                ["name"] = "Contoso.UsedControl/bundle.js",
                ["webresourceid"] = Guid.NewGuid()
            });

        var task = new TaskPcf(orgService: orgService);
        var result = await task.RemoveAsync(new PcfTaskOptions
        {
            Action = "remove",
            ControlNameOrId = "Contoso.UsedControl"
        });

        Assert.IsFalse(result.Success);
        Assert.AreEqual("DependenciesExist", result.BlockedReason);
        Assert.AreEqual(0, orgService.WriteCount, "UI references and child resources must block delete with 0 writes.");
        Assert.IsTrue(result.BlockingDependencies.Any(d => d.Source == "FormReference"));
        Assert.IsTrue(result.BlockingDependencies.Any(d => d.Source == "ViewReference"));
        Assert.IsTrue(result.BlockingDependencies.Any(d => d.Source == "TableGridReference"));
        Assert.AreEqual(1, result.ChildResources.Count);
    }

    [TestMethod]
    public async Task L308_2_Remove_UnmanagedZeroDependencies_DryRunHasZeroWrites_ExecuteSendsDeleteRequest()
    {
        var controlId = Guid.NewGuid();
        var orgService = new FakeCustomControlOrgService();
        orgService.Seed(new Entity("customcontrol", controlId)
        {
            ["customcontrolid"] = controlId,
            ["name"] = "Contoso.CleanControl",
            ["version"] = "1.0.0",
            ["ismanaged"] = false
        });

        var task = new TaskPcf(orgService: orgService);

        // 1. Dry-run: 0 writes
        var dryResult = await task.RemoveAsync(new PcfTaskOptions
        {
            Action = "remove",
            ControlNameOrId = "Contoso.CleanControl",
            DryRun = true
        });
        Assert.IsTrue(dryResult.Success && dryResult.IsDryRun);
        Assert.IsFalse(dryResult.Deleted);
        Assert.AreEqual(0, orgService.WriteCount, "Dry-run remove must perform 0 writes.");
        Assert.IsFalse(orgService.ExecutedRequests.OfType<DeleteRequest>().Any());

        // 2. Real execute: sends DeleteRequest on customcontrol
        var execResult = await task.RemoveAsync(new PcfTaskOptions
        {
            Action = "remove",
            ControlNameOrId = "Contoso.CleanControl",
            DryRun = false
        });
        Assert.IsTrue(execResult.Success && execResult.Deleted);
        Assert.AreEqual(1, orgService.WriteCount);
        var deleteReq = orgService.ExecutedRequests.OfType<DeleteRequest>().Single();
        Assert.AreEqual("customcontrol", deleteReq.Target.LogicalName);
        Assert.AreEqual(controlId, deleteReq.Target.Id);
    }

    [TestMethod]
    public void Command_ValidateSettings_RejectsMissingOrInvalidOptions()
    {
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings()));
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "bogus", Project = "." }));
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "build" }));
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "remove" }));
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "build", Project = ".", Configuration = "Staging" }));

        Assert.IsNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "build", Project = "./Example Control", Configuration = "Release" }));
        Assert.IsNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionOption = "remove", Control = "Contoso.MyControl" }));
    }
}
