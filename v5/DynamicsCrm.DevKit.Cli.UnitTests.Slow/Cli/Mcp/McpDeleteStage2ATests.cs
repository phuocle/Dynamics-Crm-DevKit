#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SiteMap;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp;

[TestClass]
[DoNotParallelize]
public sealed class McpDeleteStage2ATests
{
    private string _tempWorkspace = "";

    [TestInitialize]
    public void Init()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _tempWorkspace = Path.Combine(Path.GetTempPath(), "devkit-stage2a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempWorkspace);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (!string.IsNullOrEmpty(_tempWorkspace) && Directory.Exists(_tempWorkspace))
                Directory.Delete(_tempWorkspace, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of temp workspace
        }
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypassElicitation = false, string env = "dev")
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://stage2a-test.crm.dynamics.com"));
        return new ConnectionBundle(env, fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypassElicitation);
    }

    private static McpProgressReporter CreateReporter(List<ProgressNotificationParams> sink, string token) =>
        new((payload, _) => { sink.Add(payload); return Task.CompletedTask; }, new ProgressToken(token), minIntervalMs: 0);

    private static void SetProperty<T>(object target, string propertyName, T value)
    {
        var prop = target.GetType().GetProperty(propertyName)
            ?? throw new InvalidOperationException($"Property '{propertyName}' not found on {target.GetType().Name}.");
        prop.SetValue(target, value);
    }

    private static Entity DependencyRow(int dependentType, string dependentTypeName)
    {
        var row = new Entity("dependency", Guid.NewGuid())
        {
            ["dependencytype"] = new OptionSetValue(2),
            ["dependentcomponenttype"] = new OptionSetValue(dependentType),
            ["dependentcomponentobjectid"] = Guid.NewGuid()
        };
        row.FormattedValues["dependentcomponenttype"] = dependentTypeName;
        return row;
    }

    private static string? EntityNameOf(QueryBase query) => query switch
    {
        QueryExpression qe => qe.EntityName,
        FetchExpression fe when fe.Query.Contains("name='role'", StringComparison.OrdinalIgnoreCase) => "role",
        FetchExpression fe when fe.Query.Contains("name='report'", StringComparison.OrdinalIgnoreCase) => "report",
        _ => null
    };

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Accept1Fa(string boolField, bool value = true) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [boolField] = JsonSerializer.SerializeToElement(value)
            }
        });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Accept2Fa(string boolField, string textField, string typed) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [boolField] = JsonSerializer.SerializeToElement(true),
                [textField] = JsonSerializer.SerializeToElement(typed)
            }
        });

    // =========================================================================
    // 1. Global Choice Delete (manage_schema resource='choice', action='delete')
    // =========================================================================

    private static OptionSetMetadata MakeGlobalChoice(
        string name = "dev_priority",
        string displayName = "Priority",
        bool? isGlobal = true,
        bool? isCustom = true,
        bool? isManaged = false,
        Guid? metadataId = null)
    {
        var meta = new OptionSetMetadata(new OptionMetadataCollection
        {
            new OptionMetadata(new Label("Low", 1033), 100000000),
            new OptionMetadata(new Label("High", 1033), 100000001)
        })
        {
            Name = name,
            DisplayName = new Label(displayName, 1033),
            Description = new Label("Priority levels", 1033),
            IsGlobal = isGlobal,
            IsCustomOptionSet = isCustom,
            OptionSetType = OptionSetType.Picklist,
            MetadataId = metadataId ?? Guid.NewGuid()
        };
        SetProperty(meta, nameof(OptionSetMetadataBase.IsManaged), isManaged);
        return meta;
    }

    [TestMethod]
    public async Task ChoiceDelete_Managed_DependencyBlocked_DryRun_2FaMismatch_And_HappyPath()
    {
        using var fake = new FakeSdkClient();
        var currentChoice = MakeGlobalChoice("ms_status", "Status", isManaged: true);
        var hasDeps = false;
        var deletedNames = new List<string>();

        fake.OnExecute = req => req switch
        {
            RetrieveAllOptionSetsRequest => new RetrieveAllOptionSetsResponse
            {
                Results = new ParameterCollection { ["OptionSetMetadata"] = new OptionSetMetadataBase[] { currentChoice } }
            },
            RetrieveOptionSetRequest => new RetrieveOptionSetResponse
            {
                Results = new ParameterCollection { ["OptionSetMetadata"] = currentChoice }
            },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection
                {
                    ["EntityCollection"] = hasDeps
                        ? new EntityCollection([DependencyRow(2, "Attribute")])
                        : new EntityCollection()
                }
            },
            DeleteOptionSetRequest del => ExecuteDeleteOptionSet(del),
            _ => throw new NotSupportedException(req.GetType().Name)
        };

        OrganizationResponse ExecuteDeleteOptionSet(DeleteOptionSetRequest req)
        {
            deletedNames.Add(req.Name);
            return new DeleteOptionSetResponse();
        }

        var liveBundle = MakeBundle(fake, dryRun: false);
        var dryBundle = MakeBundle(fake, dryRun: true);

        // Managed fast-fail
        var tool = new ManageChoiceTool(fake.Client, liveBundle.Options, liveBundle.Context)
        {
            AskUser = Accept2Fa("confirmDeleteChoice", "confirmChoiceName", "ms_status"),
            WorkspaceFolder = _tempWorkspace,
            EnvironmentLabel = "dev"
        };
        var managedErr = await tool.manage_choice_async(action: "delete", optionset_name: "ms_status");
        Assert.IsTrue(managedErr.IsError == true);
        StringAssert.Contains(Text(managedErr), "managed");
        Assert.AreEqual(0, deletedNames.Count);

        // Dependency fast-fail
        currentChoice = MakeGlobalChoice("dev_priority", "Priority", isManaged: false);
        hasDeps = true;
        tool.AskUser = Accept2Fa("confirmDeleteChoice", "confirmChoiceName", "dev_priority");
        var depErr = await tool.manage_choice_async(action: "delete", optionset_name: "dev_priority");
        Assert.IsTrue(depErr.IsError == true);
        StringAssert.Contains(Text(depErr), "deletion dependencies exist");
        Assert.AreEqual(0, deletedNames.Count);

        // DryRun
        hasDeps = false;
        var dryTool = new ManageChoiceTool(fake.Client, dryBundle.Options, dryBundle.Context)
        {
            WorkspaceFolder = _tempWorkspace,
            EnvironmentLabel = "dev"
        };
        var dryRes = await dryTool.manage_choice_async(action: "delete", optionset_name: "dev_priority");
        Assert.IsTrue(dryRes.IsError != true);
        StringAssert.Contains(Text(dryRes), "Would DELETE global option set 'dev_priority'");
        Assert.AreEqual(0, deletedNames.Count);

        // 2FA mismatch
        tool.AskUser = Accept2Fa("confirmDeleteChoice", "confirmChoiceName", "wrong_name");
        var mismatch = await tool.manage_choice_async(action: "delete", optionset_name: "dev_priority");
        Assert.IsTrue(mismatch.IsError != true);
        StringAssert.Contains(Text(mismatch), "[Blocked]");
        Assert.AreEqual(0, deletedNames.Count);

        // 2FA match + progress + backup + delete
        var progressEvents = new List<ProgressNotificationParams>();
        tool.AskUser = Accept2Fa("confirmDeleteChoice", "confirmChoiceName", "dev_priority");
        CallToolResult deleted;
        using (McpProgressContext.Begin(CreateReporter(progressEvents, "choice-del")))
        {
            deleted = await tool.manage_choice_async(action: "delete", optionset_name: "dev_priority");
        }
        Assert.IsTrue(deleted.IsError != true, Text(deleted));
        StringAssert.Contains(Text(deleted), "Deleted global option set 'dev_priority'");
        CollectionAssert.AreEqual(new[] { "dev_priority" }, deletedNames);
        Assert.IsTrue(progressEvents.Count >= 4);

        var backupFiles = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "choice"), "*delete.choice.json");
        Assert.AreEqual(1, backupFiles.Length);
        StringAssert.Contains(File.ReadAllText(backupFiles[0]), "dev_priority");
    }

    // =========================================================================
    // 2. Model-Driven App Delete (manage_ui resource='app', action='delete')
    // =========================================================================

    [TestMethod]
    public async Task AppDelete_ManagedAndDependencyBlocked_And_HappyPathWithSharedSiteMapPreserved()
    {
        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        var appId = Guid.NewGuid();
        var appUniqueId = Guid.NewGuid();
        var otherAppId = Guid.NewGuid();
        var otherAppUniqueId = Guid.NewGuid();
        var siteMapId = Guid.NewGuid();
        var deletes = new List<(string Entity, Guid Id)>();

        Entity MakeApp(bool isManaged) => new("appmodule", appId)
        {
            ["appmoduleid"] = appId,
            ["appmoduleidunique"] = appUniqueId,
            ["name"] = "Sales Custom App",
            ["uniquename"] = "dev_salesapp",
            ["ismanaged"] = isManaged
        };

        var currentApp = MakeApp(isManaged: true);
        var hasDeps = false;
        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "appmodule")
                {
                    if (qe.Criteria.Conditions.Any(c => c.AttributeName == "appmoduleidunique" && c.Operator == ConditionOperator.In))
                    {
                        return new EntityCollection([
                            new Entity("appmodule", otherAppId)
                            {
                                ["appmoduleid"] = otherAppId,
                                ["appmoduleidunique"] = otherAppUniqueId,
                                ["name"] = "Other Live App",
                                ["uniquename"] = "dev_otherapp"
                            }
                        ]);
                    }
                    return new EntityCollection([currentApp]);
                }
                if (qe.EntityName == "appmodulecomponent")
                {
                    var isOtherAppCheck = qe.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.NotEqual);
                    if (isOtherAppCheck)
                        return new EntityCollection([new Entity("appmodulecomponent", Guid.NewGuid()) { ["appmoduleidunique"] = otherAppUniqueId }]);
                    return new EntityCollection([
                        new Entity("appmodulecomponent", Guid.NewGuid())
                        {
                            ["componenttype"] = new OptionSetValue(62),
                            ["objectid"] = siteMapId
                        }
                    ]);
                }
                if (qe.EntityName == "sitemap")
                    return new EntityCollection([new Entity("sitemap", siteMapId) { ["sitemapxml"] = "<SiteMap><Area Id='Area1' /></SiteMap>" }]);
            }
            return new EntityCollection();
        };
        fake.OnExecute = req => req switch
        {
            RetrieveUnpublishedMultipleRequest => new RetrieveUnpublishedMultipleResponse
            {
                Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() }
            },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection
                {
                    ["EntityCollection"] = hasDeps
                        ? new EntityCollection([DependencyRow(29, "Workflow")])
                        : new EntityCollection()
                }
            },
            _ => throw new NotSupportedException(req.GetType().Name)
        };
        fake.OnDelete = (entity, id) => deletes.Add((entity, id));

        var liveBundle = MakeBundle(fake, dryRun: false);
        var tool = new ManageAppTool(fake.Client, liveBundle.Options, liveBundle.Context)
        {
            _envFolder = "dev",
            _workspaceFolder = _tempWorkspace,
            AskUser = Accept2Fa("confirmDeleteApp", "confirmAppName", "dev_salesapp")
        };

        // Managed fast-fail
        var managedErr = await tool.manage_app(null, "delete", appId.ToString("D"));
        Assert.IsTrue(managedErr.IsError == true);
        StringAssert.Contains(Text(managedErr), "managed");

        // Dependency fast-fail
        currentApp = MakeApp(isManaged: false);
        hasDeps = true;
        var depErr = await tool.manage_app(null, "delete", appId.ToString("D"));
        Assert.IsTrue(depErr.IsError == true);
        StringAssert.Contains(Text(depErr), "deletion dependencies exist");

        // 2FA mismatch
        hasDeps = false;
        tool.AskUser = Accept2Fa("confirmDeleteApp", "confirmAppName", "wrong_app");
        var mismatch = await tool.manage_app(null, "delete", appId.ToString("D"));
        Assert.IsTrue(mismatch.IsError != true);
        StringAssert.Contains(Text(mismatch), "[Blocked]");

        // Happy path (shared SiteMap must NOT be deleted)
        tool.AskUser = Accept2Fa("confirmDeleteApp", "confirmAppName", "dev_salesapp");
        var deleted = await tool.manage_app(null, "delete", appId.ToString("D"));
        Assert.IsTrue(deleted.IsError != true, Text(deleted));
        StringAssert.Contains(Text(deleted), "Deleted model-driven app 'Sales Custom App'");
        StringAssert.Contains(Text(deleted), "shared by other apps and will NOT be deleted");
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "appmodule" && d.Id == appId));
        Assert.AreEqual(0, deletes.Count(d => d.Entity == "sitemap"));

        var backups = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "app"), "*delete.app.json");
        Assert.AreEqual(1, backups.Length);
        using var appBackupDoc = JsonDocument.Parse(File.ReadAllText(backups[0]));
        StringAssert.Contains(appBackupDoc.RootElement.GetProperty("data").GetProperty("siteMapXml").GetString(), "<SiteMap>");
    }

    // =========================================================================
    // 3. Automation Definitions Delete (manage_logic flow/workflow/business_rule/bpf)
    // =========================================================================

    [TestMethod]
    public async Task AutomationDelete_CategoryMismatch_ActiveBlocked_Flow1Fa_And_Bpf2Fa()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        var bpfId = Guid.NewGuid();
        var flowState = 1; // Activated first
        var deletes = new List<(string Entity, Guid Id)>();

        fake.OnRetrieve = (_, id, _) =>
        {
            if (id == flowId)
            {
                return new Entity("workflow", flowId)
                {
                    ["name"] = "Notify On Create",
                    ["category"] = new OptionSetValue(5),
                    ["type"] = new OptionSetValue(1),
                    ["statecode"] = new OptionSetValue(flowState),
                    ["statuscode"] = new OptionSetValue(flowState == 0 ? 1 : 2),
                    ["ismanaged"] = false,
                    ["primaryentity"] = "account",
                    ["clientdata"] = "{\"properties\":{\"definition\":{}}}"
                };
            }
            return new Entity("workflow", bpfId)
            {
                ["name"] = "Lead To Opportunity BPF",
                ["uniquename"] = "dev_leadtooppbpf",
                ["category"] = new OptionSetValue(4),
                ["type"] = new OptionSetValue(1),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1),
                ["ismanaged"] = false,
                ["primaryentity"] = "lead",
                ["xaml"] = "<Activity />"
            };
        };
        fake.OnExecute = req => req switch
        {
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() }
            },
            _ => throw new NotSupportedException(req.GetType().Name)
        };
        fake.OnDelete = (entity, id) => deletes.Add((entity, id));

        var conn = MakeBundle(fake);

        // Wrong resource category
        var wrongCat = await AutomationDelete.RunAsync(conn, "workflow", flowId, Accept1Fa("confirmDeleteAutomation"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(wrongCat.IsError == true);
        StringAssert.Contains(Text(wrongCat), "requires category 0");

        // Activated (non-Draft) fast-fail
        var activeErr = await AutomationDelete.RunAsync(conn, "flow", flowId, Accept1Fa("confirmDeleteAutomation"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(activeErr.IsError == true);
        StringAssert.Contains(Text(activeErr), "must be Draft");
        StringAssert.Contains(Text(activeErr), "action='deactivate'");

        // Draft Flow -> 1FA accepted + backup clientdata + delete
        flowState = 0;
        var flowDeleted = await AutomationDelete.RunAsync(conn, "flow", flowId, Accept1Fa("confirmDeleteAutomation"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(flowDeleted.IsError != true, Text(flowDeleted));
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "workflow" && d.Id == flowId));
        var flowBackups = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "flow"), "*delete.flow.json");
        Assert.AreEqual(1, flowBackups.Length);
        StringAssert.Contains(File.ReadAllText(flowBackups[0]), "clientData");

        // BPF -> requires 2FA (confirmProcessName)
        var bpfMismatch = await AutomationDelete.RunAsync(conn, "bpf", bpfId, Accept2Fa("confirmDeleteBpf", "confirmProcessName", "wrong"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(bpfMismatch.IsError != true);
        StringAssert.Contains(Text(bpfMismatch), "[Blocked]");
        Assert.AreEqual(0, deletes.Count(d => d.Id == bpfId));

        var bpfDeleted = await AutomationDelete.RunAsync(conn, "bpf", bpfId, Accept2Fa("confirmDeleteBpf", "confirmProcessName", "dev_leadtooppbpf"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(bpfDeleted.IsError != true, Text(bpfDeleted));
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "workflow" && d.Id == bpfId));
        var bpfBackups = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "bpf"), "*delete.bpf.json");
        Assert.AreEqual(1, bpfBackups.Length);
        using var bpfBackupDoc = JsonDocument.Parse(File.ReadAllText(bpfBackups[0]));
        StringAssert.Contains(bpfBackupDoc.RootElement.GetProperty("data").GetProperty("xaml").GetString(), "<Activity />");
    }

    // =========================================================================
    // 4. Field Security Profile Delete (manage_admin resource='field_security')
    // =========================================================================

    [TestMethod]
    public async Task FieldSecurityDelete_BuiltInSysAdminBlocked_RoleGate_And_Adaptive2FaWhenAssigned()
    {
        using var fake = new FakeSdkClient();
        var profileId = Guid.NewGuid();
        var isAdmin = false;
        var deletes = new List<(string Entity, Guid Id)>();

        fake.OnRetrieve = (_, id, _) =>
        {
            if (id == FieldSecurityDelete.SystemAdminProfileId)
                return new Entity("fieldsecurityprofile", id) { ["name"] = "System Administrator", ["ismanaged"] = false };
            return new Entity("fieldsecurityprofile", id) { ["name"] = "Finance Masking", ["description"] = "PII", ["ismanaged"] = false };
        };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() }
            },
            _ => throw new NotSupportedException(req.GetType().Name)
        };
        fake.OnRetrieveMultiple = query => EntityNameOf(query) switch
        {
            "role" => isAdmin
                ? new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }])
                : new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "Basic User" }]),
            "fieldpermission" => new EntityCollection([
                new Entity("fieldpermission", Guid.NewGuid())
                {
                    ["entityname"] = "contact",
                    ["attributelogicalname"] = "dev_ssn",
                    ["canread"] = new OptionSetValue(4),
                    ["cancreate"] = new OptionSetValue(0),
                    ["canupdate"] = new OptionSetValue(0)
                }
            ]),
            "systemuser" => new EntityCollection([new Entity("systemuser", Guid.NewGuid()) { ["fullname"] = "Alice Admin" }]),
            "team" => new EntityCollection(),
            _ => new EntityCollection()
        };
        fake.OnDelete = (entity, id) => deletes.Add((entity, id));

        var conn = MakeBundle(fake);

        // Built-in SysAdmin profile blocked
        var sysAdminErr = await FieldSecurityDelete.RunAsync(conn, FieldSecurityDelete.SystemAdminProfileId, Accept1Fa("confirmDeleteFieldSecurityProfile"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(sysAdminErr.IsError == true);
        StringAssert.Contains(Text(sysAdminErr), "built-in System Administrator");

        // RoleGate blocks non-SysAdmin
        isAdmin = false;
        var roleErr = await FieldSecurityDelete.RunAsync(conn, profileId, Accept2Fa("confirmDeleteFieldSecurityProfile", "confirmProfileName", "Finance Masking"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(roleErr.IsError == true);
        StringAssert.Contains(Text(roleErr), "System Administrator");

        // SysAdmin + assigned users -> requires 2FA
        isAdmin = true;
        var mismatch = await FieldSecurityDelete.RunAsync(conn, profileId, Accept2Fa("confirmDeleteFieldSecurityProfile", "confirmProfileName", "wrong"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(mismatch.IsError != true);
        StringAssert.Contains(Text(mismatch), "[Blocked]");

        var deleted = await FieldSecurityDelete.RunAsync(conn, profileId, Accept2Fa("confirmDeleteFieldSecurityProfile", "confirmProfileName", "Finance Masking"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(deleted.IsError != true, Text(deleted));
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "fieldsecurityprofile" && d.Id == profileId));

        var backups = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "field_security"), "*delete.fieldsecurity.json");
        Assert.AreEqual(1, backups.Length);
        StringAssert.Contains(File.ReadAllText(backups[0]), "dev_ssn");
    }

    // =========================================================================
    // 5. Connection Reference Delete (manage_admin resource='connection_ref')
    // =========================================================================

    [TestMethod]
    public async Task ConnectionRefDelete_DynamicDependencyBlocked_Declined_And_HappyPath()
    {
        using var fake = new FakeSdkClient();
        var refId = Guid.NewGuid();
        var hasDeps = true;
        var deletes = new List<(string Entity, Guid Id)>();

        fake.OnRetrieveMultiple = query => EntityNameOf(query) switch
        {
            "connectionreference" => new EntityCollection([
                new Entity("connectionreference", refId)
                {
                    ["connectionreferenceid"] = refId,
                    ["connectionreferencelogicalname"] = "dev_sharedcommondataservice",
                    ["connectionreferencedisplayname"] = "Dataverse Ref",
                    ["connectorid"] = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps",
                    ["connectionid"] = "conn-123",
                    ["ismanaged"] = false,
                    ["statecode"] = new OptionSetValue(0)
                }
            ]),
            "solutioncomponentdefinition" => new EntityCollection([
                new Entity("solutioncomponentdefinition", Guid.NewGuid())
                {
                    ["primaryentityname"] = "connectionreference",
                    ["solutioncomponenttype"] = 10042
                }
            ]),
            _ => new EntityCollection()
        };
        fake.OnExecute = req => req switch
        {
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection
                {
                    ["EntityCollection"] = hasDeps
                        ? new EntityCollection([DependencyRow(29, "Workflow")])
                        : new EntityCollection()
                }
            },
            _ => throw new NotSupportedException(req.GetType().Name)
        };
        fake.OnDelete = (entity, id) => deletes.Add((entity, id));

        var conn = MakeBundle(fake);

        // Dynamic dependency (Cloud Flow) blocks delete
        var depErr = await ConnectionReferenceOperations.RunAsync(conn, "delete", "dev_sharedcommondataservice", null, McpPayload.From(null), Accept1Fa("confirmDeleteConnectionReference"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(depErr.IsError == true);
        StringAssert.Contains(Text(depErr), "deletion dependencies exist");

        // Checkbox false declined (treatFalseAsDeclined)
        hasDeps = false;
        var declined = await ConnectionReferenceOperations.RunAsync(conn, "delete", "dev_sharedcommondataservice", null, McpPayload.From(null), Accept1Fa("confirmDeleteConnectionReference", false), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(declined.IsError != true);
        StringAssert.Contains(Text(declined), "[Blocked]");
        Assert.AreEqual(0, deletes.Count);

        // Happy path
        var deleted = await ConnectionReferenceOperations.RunAsync(conn, "delete", "dev_sharedcommondataservice", null, McpPayload.From(null), Accept1Fa("confirmDeleteConnectionReference", true), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(deleted.IsError != true, Text(deleted));
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "connectionreference" && d.Id == refId));
        var backups = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "connection_ref"), "*delete.connectionref.json");
        Assert.AreEqual(1, backups.Length);
    }

    // =========================================================================
    // 6. Publisher Delete (manage_admin resource='publisher', action='delete')
    // =========================================================================

    [TestMethod]
    public async Task PublisherDelete_ProtectedAndDependentSolutionsBlocked_And_HappyPath()
    {
        using var fake = new FakeSdkClient();
        var pubId = Guid.NewGuid();
        var defaultPubId = Guid.NewGuid();
        var hasSolutions = true;
        var deletes = new List<(string Entity, Guid Id)>();

        fake.OnRetrieve = (_, id, _) =>
        {
            if (id == defaultPubId)
                return new Entity("publisher", defaultPubId) { ["uniquename"] = "DefaultPublisherOrg1", ["friendlyname"] = "Default Publisher", ["customizationprefix"] = "cr123", ["isreadonly"] = false };
            return new Entity("publisher", pubId) { ["uniquename"] = "contosopub", ["friendlyname"] = "Contoso Publisher", ["customizationprefix"] = "ctr", ["customizationoptionvalueprefix"] = 10000, ["isreadonly"] = false };
        };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
            _ => throw new NotSupportedException(req.GetType().Name)
        };
        fake.OnRetrieveMultiple = query => EntityNameOf(query) switch
        {
            "role" => new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]),
            "solution" => hasSolutions
                ? new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoCore", ["friendlyname"] = "Contoso Core", ["version"] = "1.0.0.0", ["ismanaged"] = false }])
                : new EntityCollection(),
            _ => new EntityCollection()
        };
        fake.OnDelete = (entity, id) => deletes.Add((entity, id));

        var conn = MakeBundle(fake);

        // Protected DefaultPublisher fast-fail
        var protectedErr = await PublisherManagement.RunAsync(conn, "delete", defaultPubId.ToString("D"), McpPayload.From(null), Accept1Fa("confirmDeletePublisher"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(protectedErr.IsError == true);
        StringAssert.Contains(Text(protectedErr), "protected");

        // Dependent solution fast-fail
        var solErr = await PublisherManagement.RunAsync(conn, "delete", pubId.ToString("D"), McpPayload.From(null), Accept1Fa("confirmDeletePublisher"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(solErr.IsError == true);
        StringAssert.Contains(Text(solErr), "ContosoCore");

        // Happy path
        hasSolutions = false;
        var deleted = await PublisherManagement.RunAsync(conn, "delete", pubId.ToString("D"), McpPayload.From(null), Accept1Fa("confirmDeletePublisher"), () => Task.FromResult<string?>(_tempWorkspace), CancellationToken.None);
        Assert.IsTrue(deleted.IsError != true, Text(deleted));
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "publisher" && d.Id == pubId));
        var backups = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "publisher"), "*delete.publisher.json");
        Assert.AreEqual(1, backups.Length);
    }

    // =========================================================================
    // 7. SSRS Report Delete (manage_assets resource='report', action='delete')
    // =========================================================================

    [TestMethod]
    public async Task ReportDelete_ManagedAndChildSubReportBlocked_And_HappyPathSavesRdlAndMetaBackup()
    {
        using var fake = new FakeSdkClient();
        var reportId = Guid.NewGuid();
        var isManaged = true;
        var hasChildren = false;
        var deletes = new List<(string Entity, Guid Id)>();

        Entity BuildReportEntity() => new("report", reportId)
        {
            ["reportid"] = reportId,
            ["name"] = "Invoice Summary",
            ["filename"] = "InvoiceSummary.rdl",
            ["languagecode"] = 1033,
            ["ismanaged"] = isManaged,
            ["iscustomreport"] = true,
            ["bodytext"] = "<Report><Body>Invoice RDL</Body></Report>"
        };

        fake.OnRetrieve = (_, _, _) => BuildReportEntity();
        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "report")
            {
                var isChildLookup = qe.Criteria.Conditions.Any(c => string.Equals(c.AttributeName, "parentreportid", StringComparison.OrdinalIgnoreCase));
                if (isChildLookup)
                    return hasChildren
                        ? new EntityCollection([new Entity("report", Guid.NewGuid()) { ["name"] = "Invoice Line Subreport" }])
                        : new EntityCollection();
                return new EntityCollection([BuildReportEntity()]);
            }
            return new EntityCollection();
        };
        fake.OnExecute = req => req switch
        {
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() }
            },
            _ => throw new NotSupportedException(req.GetType().Name)
        };
        fake.OnDelete = (entity, id) => deletes.Add((entity, id));

        var liveBundle = MakeBundle(fake, dryRun: false);
        var tool = new ManageReportTool(fake.Client, liveBundle.Options, liveBundle.Context, liveBundle.ConnectionInfo)
        {
            _envFolder = "dev",
            _workspaceFolder = _tempWorkspace,
            AskUser = Accept1Fa("confirmDeleteReport")
        };

        // Managed fast-fail
        var managedErr = await tool.manage_report(null, action: "delete", report_id: reportId.ToString("D"));
        Assert.IsTrue(managedErr.IsError == true);
        StringAssert.Contains(Text(managedErr), "managed");

        // Child sub-report fast-fail
        isManaged = false;
        hasChildren = true;
        var childErr = await tool.manage_report(null, action: "delete", report_id: reportId.ToString("D"));
        Assert.IsTrue(childErr.IsError == true);
        StringAssert.Contains(Text(childErr), "child sub-report");

        // Happy path -> paired .rdl + .meta.json backup + delete
        hasChildren = false;
        var deleted = await tool.manage_report(null, action: "delete", report_id: reportId.ToString("D"));
        Assert.IsTrue(deleted.IsError != true, Text(deleted));
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "report" && d.Id == reportId));

        var reportBackupDir = Path.Combine(_tempWorkspace, ".devkit", "dev", "report");
        var rdlBackups = Directory.GetFiles(reportBackupDir, "*delete.rdl");
        var metaBackups = Directory.GetFiles(reportBackupDir, "*delete.meta.json");
        Assert.AreEqual(1, rdlBackups.Length);
        Assert.AreEqual(1, metaBackups.Length);
        StringAssert.Contains(File.ReadAllText(rdlBackups[0]), "Invoice RDL");
    }

    // =========================================================================
    // 8. Mobile Offline Profile Delete (manage_ui resource='offline_profile')
    // =========================================================================

    [TestMethod]
    public async Task OfflineProfileDelete_ManagedRoleGateDepBlocked_And_HappyPathWithBackup()
    {
        using var fake = new FakeSdkClient();
        var profileId = Guid.NewGuid();
        var isManaged = true;
        var hasDeps = false;
        var isAdmin = false;
        var deletes = new List<(string Entity, Guid Id)>();

        fake.OnRetrieveMultiple = query => EntityNameOf(query) switch
        {
            "role" => isAdmin
                ? new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }])
                : new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "Basic User" }]),
            "mobileofflineprofile" => new EntityCollection([
                new Entity("mobileofflineprofile", profileId)
                {
                    ["mobileofflineprofileid"] = profileId,
                    ["name"] = "Field Sales Offline",
                    ["description"] = "Field reps",
                    ["ismanaged"] = isManaged
                }
            ]),
            "mobileofflineprofileitem" => new EntityCollection([
                new Entity("mobileofflineprofileitem", Guid.NewGuid())
                {
                    ["name"] = "Account",
                    ["selectedentitytypecode"] = 1,
                    ["recorddistributioncriteria"] = new OptionSetValue(1)
                }
            ]),
            _ => new EntityCollection()
        };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection
                {
                    ["EntityCollection"] = hasDeps
                        ? new EntityCollection([DependencyRow(80, "AppModule")])
                        : new EntityCollection()
                }
            },
            _ => throw new NotSupportedException(req.GetType().Name)
        };
        fake.OnDelete = (entity, id) => deletes.Add((entity, id));

        var conn = MakeBundle(fake);

        // Managed fast-fail
        var managedErr = await MobileOfflineProfileOperations.RunAsync(conn, "delete", null, profileId.ToString("D"), null, McpPayload.From(null), CancellationToken.None, Accept1Fa("confirmDeleteOfflineProfile"), () => Task.FromResult(_tempWorkspace));
        Assert.IsTrue(managedErr.IsError == true);
        StringAssert.Contains(Text(managedErr), "managed");

        // Dependency fast-fail
        isManaged = false;
        hasDeps = true;
        var depErr = await MobileOfflineProfileOperations.RunAsync(conn, "delete", null, profileId.ToString("D"), null, McpPayload.From(null), CancellationToken.None, Accept1Fa("confirmDeleteOfflineProfile"), () => Task.FromResult(_tempWorkspace));
        Assert.IsTrue(depErr.IsError == true);
        StringAssert.Contains(Text(depErr), "deletion dependencies exist");

        // Non-SysAdmin RoleGate
        hasDeps = false;
        isAdmin = false;
        var roleErr = await MobileOfflineProfileOperations.RunAsync(conn, "delete", null, profileId.ToString("D"), null, McpPayload.From(null), CancellationToken.None, Accept1Fa("confirmDeleteOfflineProfile"), () => Task.FromResult(_tempWorkspace));
        Assert.IsTrue(roleErr.IsError == true);
        StringAssert.Contains(Text(roleErr), "System Administrator");

        // Happy path
        isAdmin = true;
        var deleted = await MobileOfflineProfileOperations.RunAsync(conn, "delete", null, profileId.ToString("D"), null, McpPayload.From(null), CancellationToken.None, Accept1Fa("confirmDeleteOfflineProfile"), () => Task.FromResult(_tempWorkspace));
        Assert.IsTrue(deleted.IsError != true, Text(deleted));
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "mobileofflineprofile" && d.Id == profileId));

        var backups = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "offline_profile"), "*delete.offline-profile.json");
        Assert.AreEqual(1, backups.Length);
        StringAssert.Contains(File.ReadAllText(backups[0]), "Field Sales Offline");
    }

    // =========================================================================
    // 9. Orphan SiteMap Reference Check & SiteMap Delete (manage_ui resource='sitemap')
    // =========================================================================

    [TestMethod]
    public async Task AppDelete_StaleAppModuleComponentRows_DoesNotMarkSiteMapAsShared()
    {
        using var fake = new FakeSdkClient();
        var appId = Guid.NewGuid();
        var appUniqueId = Guid.NewGuid();
        var siteMapId = Guid.NewGuid();
        var deletes = new List<(string Entity, Guid Id)>();

        var staleAppUniqueIds = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        var currentApp = new Entity("appmodule", appId)
        {
            ["appmoduleid"] = appId,
            ["appmoduleidunique"] = appUniqueId,
            ["name"] = "MCP Delete Fixture App",
            ["uniquename"] = "abizt_mcp_delete_app",
            ["ismanaged"] = false
        };

        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "appmodule")
                {
                    if (qe.Criteria.Conditions.Any(c => c.AttributeName == "appmoduleidunique" && c.Operator == ConditionOperator.In))
                        return new EntityCollection(); // All 5 referencing apps were already deleted
                    return new EntityCollection([currentApp]);
                }
                if (qe.EntityName == "appmodulecomponent")
                {
                    var isOtherAppCheck = qe.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.NotEqual);
                    if (isOtherAppCheck)
                    {
                        return new EntityCollection(staleAppUniqueIds.Select(id =>
                            new Entity("appmodulecomponent", Guid.NewGuid())
                            {
                                ["appmoduleidunique"] = new EntityReference("appmodule", id)
                            }).ToList());
                    }
                    return new EntityCollection([
                        new Entity("appmodulecomponent", Guid.NewGuid())
                        {
                            ["componenttype"] = new OptionSetValue(62),
                            ["objectid"] = siteMapId
                        }
                    ]);
                }
                if (qe.EntityName == "sitemap")
                    return new EntityCollection([new Entity("sitemap", siteMapId) { ["sitemapxml"] = "<SiteMap><Area Id='Area1' /></SiteMap>" }]);
            }
            return new EntityCollection();
        };
        fake.OnExecute = req => req switch
        {
            RetrieveUnpublishedMultipleRequest => new RetrieveUnpublishedMultipleResponse
            {
                Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() }
            },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() }
            },
            _ => throw new NotSupportedException(req.GetType().Name)
        };
        fake.OnDelete = (entity, id) => deletes.Add((entity, id));

        var liveBundle = MakeBundle(fake, dryRun: false);
        var tool = new ManageAppTool(fake.Client, liveBundle.Options, liveBundle.Context)
        {
            _envFolder = "dev",
            _workspaceFolder = _tempWorkspace,
            AskUser = Accept2Fa("confirmDeleteApp", "confirmAppName", "abizt_mcp_delete_app")
        };

        var deleted = await tool.manage_app(null, "delete", appId.ToString("D"));
        Assert.IsTrue(deleted.IsError != true, Text(deleted));
        var msg = Text(deleted);
        Assert.IsFalse(msg.Contains("shared by other apps", StringComparison.OrdinalIgnoreCase), $"Unexpected shared message: {msg}");
        StringAssert.Contains(msg, "will NOT be deleted automatically");
        StringAssert.Contains(msg, "manage_ui(resource='sitemap', action='delete'");
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "appmodule" && d.Id == appId));
        Assert.AreEqual(0, deletes.Count(d => d.Entity == "sitemap"));

        var backups = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "app"), "*delete.app.json");
        Assert.AreEqual(1, backups.Length);
        using var appBackupDoc = JsonDocument.Parse(File.ReadAllText(backups[0]));
        Assert.IsFalse(appBackupDoc.RootElement.GetProperty("data").GetProperty("siteMapShared").GetBoolean());
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public async Task SiteMapDelete_Guards_DryRun_2FaMismatch_And_HappyPathWithBackupAndPublish(bool? publish, bool fail)
    {
        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        var siteMapId = Guid.NewGuid();
        var liveAppId = Guid.NewGuid();
        var liveAppUniqueId = Guid.NewGuid();
        var staleAppUniqueId = Guid.NewGuid();
        var deletes = new List<(string Entity, Guid Id)>();
        var publishes = new List<string>();

        bool siteMapExists = true;
        bool isManaged = true;
        string? uniqueName = "abizt_mcp_delete_appSiteMap";
        bool hasStaleRow = false;
        bool hasLiveApp = false;
        bool hasDeps = false;

        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "sitemap")
                {
                    if (!siteMapExists)
                        return new EntityCollection();
                    return new EntityCollection([
                        new Entity("sitemap", siteMapId)
                        {
                            ["sitemapid"] = siteMapId,
                            ["sitemapname"] = "MCP Delete Fixture App SiteMap",
                            ["sitemapnameunique"] = uniqueName,
                            ["ismanaged"] = isManaged,
                            ["isappaware"] = false,
                            ["sitemapxml"] = "<SiteMap><Area Id='Area1' /></SiteMap>"
                        }
                    ]);
                }
                if (qe.EntityName == "appmodulecomponent")
                {
                    var rows = new List<Entity>();
                    if (hasStaleRow)
                        rows.Add(new Entity("appmodulecomponent", Guid.NewGuid()) { ["appmoduleidunique"] = new EntityReference("appmodule", staleAppUniqueId) });
                    if (hasLiveApp)
                        rows.Add(new Entity("appmodulecomponent", Guid.NewGuid()) { ["appmoduleidunique"] = liveAppUniqueId });
                    return new EntityCollection(rows);
                }
                if (qe.EntityName == "appmodule")
                {
                    if (!hasLiveApp)
                        return new EntityCollection();
                    return new EntityCollection([
                        new Entity("appmodule", liveAppId)
                        {
                            ["appmoduleid"] = liveAppId,
                            ["appmoduleidunique"] = liveAppUniqueId,
                            ["name"] = "Live App",
                            ["uniquename"] = "abizt_live_app"
                        }
                    ]);
                }
            }
            return new EntityCollection();
        };
        fake.OnExecute = req => req switch
        {
            RetrieveUnpublishedMultipleRequest => new RetrieveUnpublishedMultipleResponse
            {
                Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() }
            },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection
                {
                    ["EntityCollection"] = hasDeps
                        ? new EntityCollection([DependencyRow(80, "AppModule")])
                        : new EntityCollection()
                }
            },
            PublishXmlRequest pub => HandlePublish(pub),
            _ => throw new NotSupportedException(req.GetType().Name)
        };
        OrganizationResponse HandlePublish(PublishXmlRequest pub)
        {
            publishes.Add(pub.ParameterXml);
            if (fail) throw new InvalidOperationException("Publish fault");
            return new PublishXmlResponse();
        }
        fake.OnDelete = (entity, id) => deletes.Add((entity, id));

        // ManageUiTool routing & parameter validation
        var resolver = A.Fake<IMcpConnectionResolver>();
        var dryBundle = MakeBundle(fake, dryRun: true);
        A.CallTo(() => resolver.StartupEnvId).Returns("dev");
        A.CallTo(() => resolver.ResolveAsync(A<string?>._, A<CancellationToken>._))
            .Returns(Task.FromResult(dryBundle));
        var uiTool = new ManageUiTool(resolver);

        var invalidAction = await uiTool.InvokeAsync(resource: "sitemap", action: "invalid_action", id: siteMapId.ToString("D"));
        Assert.IsTrue(invalidAction.IsError == true);
        StringAssert.Contains(Text(invalidAction), "Invalid action");

        var missingId = await uiTool.InvokeAsync(resource: "sitemap", action: "delete");
        Assert.IsTrue(missingId.IsError == true);
        StringAssert.Contains(Text(missingId), "non-empty SiteMap GUID");

        var extraParam = await uiTool.InvokeAsync(resource: "sitemap", action: "delete", id: siteMapId.ToString("D"), name: "extra");
        Assert.IsTrue(extraParam.IsError == true);
        StringAssert.Contains(Text(extraParam), "Omit entity_name, name, and solution_name");

        var liveConn = MakeBundle(fake, dryRun: false);

        // Not found
        siteMapExists = false;
        var notFound = await SiteMapDelete.RunAsync(liveConn, siteMapId, () => Task.FromResult(_tempWorkspace), CancellationToken.None, null);
        Assert.IsTrue(notFound.IsError == true);
        StringAssert.Contains(Text(notFound), "not found");
        siteMapExists = true;

        // Managed fast-fail
        var managedErr = await SiteMapDelete.RunAsync(liveConn, siteMapId, () => Task.FromResult(_tempWorkspace), CancellationToken.None, null);
        Assert.IsTrue(managedErr.IsError == true);
        StringAssert.Contains(Text(managedErr), "managed");
        isManaged = false;

        // Default / unnamed SiteMap fast-fail
        foreach (var blockedUniqueName in new string?[] { null, "SiteMap", "Default" })
        {
            uniqueName = blockedUniqueName;
            var defaultErr = await SiteMapDelete.RunAsync(liveConn, siteMapId, () => Task.FromResult(_tempWorkspace), CancellationToken.None, null);
            Assert.IsTrue(defaultErr.IsError == true);
            StringAssert.Contains(Text(defaultErr), "default or unnamed");
        }
        uniqueName = "abizt_mcp_delete_appSiteMap";

        // Live app reference fast-fail
        hasLiveApp = true;
        var liveAppErr = await SiteMapDelete.RunAsync(liveConn, siteMapId, () => Task.FromResult(_tempWorkspace), CancellationToken.None, null);
        Assert.IsTrue(liveAppErr.IsError == true);
        StringAssert.Contains(Text(liveAppErr), "still referenced by 1 live model-driven app");
        hasLiveApp = false;

        // SDK dependency fast-fail
        hasDeps = true;
        var depErr = await SiteMapDelete.RunAsync(liveConn, siteMapId, () => Task.FromResult(_tempWorkspace), CancellationToken.None, null);
        Assert.IsTrue(depErr.IsError == true);
        StringAssert.Contains(Text(depErr), "deletion dependencies exist");
        hasDeps = false;

        // Stale appmodulecomponent rows do NOT block; dry-run via ManageUiTool succeeds with 0 deletes
        hasStaleRow = true;
        var dryResult = await uiTool.InvokeAsync(resource: "sitemap", action: "delete", id: siteMapId.ToString("D"));
        Assert.IsTrue(dryResult.IsError != true, Text(dryResult));
        StringAssert.Contains(Text(dryResult), "Would DELETE unmanaged, unreferenced SiteMap");
        Assert.AreEqual(0, deletes.Count);
        Assert.AreEqual(0, publishes.Count);

        // 2FA mismatch
        var mismatch = await SiteMapDelete.RunAsync(
            liveConn, siteMapId, () => Task.FromResult(_tempWorkspace), CancellationToken.None,
            Accept2Fa("confirmDeleteSiteMap", "confirmSiteMapName", "wrong_sitemap"));
        Assert.IsTrue(mismatch.IsError != true);
        StringAssert.Contains(Text(mismatch), "[Blocked]");
        Assert.AreEqual(0, deletes.Count);

        using var workspace = WorkspaceFolderHelper.OverrideCurrentDirectory(_tempWorkspace);
        var router = new ManageUiTool(DraftFixture.Resolver(MakeBundle(fake, bypassElicitation: true)));
        var payload = new System.Text.Json.Nodes.JsonObject();
        if (publish.HasValue) payload["publish"] = publish.Value;
        var deleted = await router.InvokeAsync(resource: "sitemap", action: "delete", id: siteMapId.ToString(), payload: payload);
        Assert.IsTrue(deleted.IsError != true, Text(deleted));
        StringAssert.Contains(Text(deleted), "Deleted SiteMap");
        StringAssert.Contains(Text(deleted), fail ? "Publishing failed" : publish == false ? "Publish skipped" : "and published");
        var data = deleted.StructuredContent!.Value;
        Assert.AreEqual(fail ? "deleted_publish_failed" : "deleted", data.GetProperty("status").GetString());
        Assert.AreEqual(publish != false && !fail, data.GetProperty("published").GetBoolean());
        Assert.AreEqual(1, deletes.Count(d => d.Entity == "sitemap" && d.Id == siteMapId));
        Assert.AreEqual(publish == false ? 0 : 1, publishes.Count);
        if (publishes.Count > 0) StringAssert.Contains(publishes[0], "<sitemaps>");

        var backups = Directory.GetFiles(Path.Combine(_tempWorkspace, ".devkit", "dev", "sitemap"), "*delete.sitemap.json");
        Assert.AreEqual(1, backups.Length);
        using var backupDoc = JsonDocument.Parse(File.ReadAllText(backups[0]));
        StringAssert.Contains(backupDoc.RootElement.GetProperty("data").GetProperty("siteMapXml").GetString(), "<SiteMap>");
    }
}
