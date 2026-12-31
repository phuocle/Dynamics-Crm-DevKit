using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Theme;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.View;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;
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
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp;

[TestClass]
[DoNotParallelize]
public sealed class McpDeleteUndoWave3And4Tests
{
    private string _tempDir = "";
    private string _origCwd = "";

    [TestInitialize]
    public void Init()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _origCwd = Environment.CurrentDirectory;
        _tempDir = Path.Combine(Path.GetTempPath(), $"devkit_w34_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        Environment.CurrentDirectory = _tempDir;
    }

    [TestCleanup]
    public void Cleanup()
    {
        Environment.CurrentDirectory = _origCwd;
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static string Text(CallToolResult r) =>
        r.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, string host = "dev.crm.dynamics.com", bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri($"https://{host}/"));
        return new ConnectionBundle("dev", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload Payload(JsonObject? obj = null) => McpPayload.From(obj);

    private static Entity SysAdminRole() => new("role", Guid.NewGuid())
    {
        ["name"] = "System Administrator",
        ["roletemplateid"] = new EntityReference("roletemplate", new Guid("627090ff-40a3-4053-8790-584edc5be201"))
    };

    private static bool IsRoleQuery(QueryBase query) =>
        (query is QueryExpression qe && qe.EntityName == "role") ||
        (query is FetchExpression fe && fe.Query.Contains("role", StringComparison.OrdinalIgnoreCase));

    // =========================================================================
    // Wave 3: UI (Theme, Offline Profile, Personal View)
    // =========================================================================

    [TestMethod]
    public async Task Wave3_Theme_DeleteAndUndo_WithCrossEnvGuard()
    {
        using var fake = new FakeSdkClient();
        var themeId = Guid.NewGuid();
        var logoId = Guid.NewGuid();
        var created = new List<Entity>();
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            DeleteRequest => new DeleteResponse(),
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return new EntityCollection(new List<Entity> { SysAdminRole() });
            if (q is QueryExpression qe && qe.EntityName == "theme")
            {
                return new EntityCollection(new List<Entity>
                {
                    new("theme", themeId)
                    {
                        ["themeid"] = themeId,
                        ["name"] = "Contoso Brand",
                        ["isdefaulttheme"] = false,
                        ["type"] = true,
                        ["logoid"] = new EntityReference("webresource", logoId),
                        ["logotooltip"] = "Contoso Logo",
                        ["navbarbackgroundcolor"] = "#112233",
                        ["maincolor"] = "#445566"
                    }
                });
            }
            return new EntityCollection();
        };
        fake.OnCreate = e => { if (e.Id == Guid.Empty) e.Id = Guid.NewGuid(); created.Add(e); return e.Id; };

        var conn = MakeBundle(fake);
        Task<string> Ws() => Task.FromResult(_tempDir);

        var del = await ManageThemeTool.RunAsync(conn, "delete", themeId.ToString("D"), null, null, Payload(), null, CancellationToken.None, Ws);
        Assert.IsFalse(del.IsError == true, Text(del));
        var bak = del.StructuredContent!.Value.GetProperty("backupPath").GetString()!;

        // Cross-env blocked
        var prodConn = MakeBundle(fake, host: "prod.crm.dynamics.com");
        var blocked = await ManageThemeTool.RunAsync(prodConn, "undo", null, null, null, Payload(new JsonObject { ["backup_path"] = bak }), null, CancellationToken.None, Ws);
        Assert.IsTrue(blocked.IsError == true);
        Assert.AreEqual("blocked_cross_environment", blocked.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());

        // Same-env succeeds
        var undo = await ManageThemeTool.RunAsync(conn, "undo", null, null, null, Payload(new JsonObject { ["backup_path"] = bak }), null, CancellationToken.None, Ws);
        Assert.IsFalse(undo.IsError == true, Text(undo));
        var restored = created.Single(e => e.LogicalName == "theme");
        Assert.AreEqual(themeId, restored.Id);
        Assert.AreEqual("#112233", restored.GetAttributeValue<string>("navbarbackgroundcolor"));
        Assert.AreEqual(logoId, restored.GetAttributeValue<EntityReference>("logoid").Id);
    }

    [TestMethod]
    public async Task Wave3_OfflineProfile_ProfileAndItem_UndoRoundTrip()
    {
        using var fake = new FakeSdkClient();
        var profileId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var created = new List<Entity>();
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            DeleteRequest => new DeleteResponse(),
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return new EntityCollection(new List<Entity> { SysAdminRole() });
            if (q is QueryExpression qe && qe.EntityName == "mobileofflineprofile")
                return new EntityCollection(new List<Entity> { new("mobileofflineprofile", profileId) { ["name"] = "Field Sales", ["description"] = "Desc", ["ismanaged"] = false } });
            if (q is QueryExpression qe2 && qe2.EntityName == "mobileofflineprofileitem")
                return new EntityCollection(new List<Entity>
                {
                    new("mobileofflineprofileitem", itemId)
                    {
                        ["name"] = "Account",
                        ["selectedentitytypecode"] = 1,
                        ["recorddistributioncriteria"] = new OptionSetValue(1),
                        ["isvisibleingrid"] = true
                    }
                });
            return new EntityCollection();
        };
        fake.OnCreate = e => { if (e.Id == Guid.Empty) e.Id = Guid.NewGuid(); created.Add(e); return e.Id; };

        var conn = MakeBundle(fake);
        Task<string> Ws() => Task.FromResult(_tempDir);

        var del = await MobileOfflineProfileOperations.RunAsync(conn, "delete", null, profileId.ToString("D"), null, Payload(), CancellationToken.None, null, Ws);
        Assert.IsFalse(del.IsError == true, Text(del));
        var bak = del.StructuredContent!.Value.GetProperty("backupPath").GetString()!;

        var undo = await MobileOfflineProfileOperations.RunAsync(conn, "undo", null, null, null, Payload(new JsonObject { ["backup_path"] = bak }), CancellationToken.None, null, Ws);
        Assert.IsFalse(undo.IsError == true, Text(undo));
        Assert.IsTrue(created.Any(e => e.LogicalName == "mobileofflineprofile" && e.Id == profileId));
        Assert.IsTrue(created.Any(e => e.LogicalName == "mobileofflineprofileitem" && e.Id == itemId));

        // Item-only backup undo
        var itemBak = Path.Combine(_tempDir, "single-remove-entity.offline-item.json");
        File.WriteAllText(itemBak, TestBackupEnvelopeHelper.Wrap("offline_profile", new
        {
            profileId,
            itemId,
            itemName = "Contact",
            entityTypeCode = 2,
            criteria = "AllRecords",
            isVisibleInGrid = true
        }, action: "remove_entity", environmentHost: "dev.crm.dynamics.com"));
        created.Clear();
        var undoItem = await MobileOfflineProfileOperations.RunAsync(conn, "undo", null, null, null, Payload(new JsonObject { ["backup_path"] = itemBak }), CancellationToken.None, null, Ws);
        Assert.IsFalse(undoItem.IsError == true, Text(undoItem));
        Assert.AreEqual(1, created.Count(e => e.LogicalName == "mobileofflineprofileitem"));
    }

    [TestMethod]
    public async Task Wave3_PersonalView_DeleteSavesSharedPrincipals_AndUndoNeverAutoReshares()
    {
        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        var viewId = Guid.NewGuid();
        var sharedUserId = Guid.NewGuid();
        var created = new List<Entity>();
        var grantAccessCalls = 0;

        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe && qe.EntityName == "userquery")
            {
                return new EntityCollection(new List<Entity>
                {
                    new("userquery", viewId)
                    {
                        ["userqueryid"] = viewId,
                        ["name"] = "My Accounts",
                        ["returnedtypecode"] = "account",
                        ["querytype"] = 0,
                        ["fetchxml"] = "<fetch><entity name='account'><attribute name='name'/></entity></fetch>",
                        ["layoutxml"] = "<grid name='resultset'><row name='result' id='accountid'><cell name='name' width='200'/></row></grid>"
                    }
                });
            }
            if (q is QueryExpression qe2 && qe2.EntityName == "principalobjectaccess")
            {
                return new EntityCollection(new List<Entity>
                {
                    new("principalobjectaccess", Guid.NewGuid())
                    {
                        ["principalid"] = sharedUserId,
                        ["principaltypecode"] = "systemuser",
                        ["accessrightsmask"] = 1
                    }
                });
            }
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is GrantAccessRequest) grantAccessCalls++;
            if (req is DeleteRequest) return new DeleteResponse();
            return new OrganizationResponse();
        };
        fake.OnCreate = e => { if (e.Id == Guid.Empty) e.Id = Guid.NewGuid(); created.Add(e); return e.Id; };

        var conn = MakeBundle(fake);
        var del = await ViewPersonalAndCopyOperations.DeletePersonalViewAsync(conn, viewId, Payload(), null, CancellationToken.None, () => Task.FromResult(_tempDir));
        Assert.IsFalse(del.IsError == true, Text(del));
        var bak = del.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        StringAssert.Contains(File.ReadAllText(bak), sharedUserId.ToString("D"));

        // Undo via ManageViewTool (clear RetrieveMultiple so view appears deleted)
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        var viewTool = new ManageViewTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true), null!)
        {
            _environmentHost = "dev.crm.dynamics.com"
        };
        var undo = await viewTool.manage_view(null!, action: "undo", backup_path: bak);
        Assert.IsFalse(undo.IsError == true, Text(undo));
        Assert.IsTrue(created.Any(e => e.LogicalName == "userquery" && e.Id == viewId));
        Assert.AreEqual(0, grantAccessCalls, "Personal view undo must NEVER auto-re-share.");
    }

    // =========================================================================
    // Wave 3: Assets (WebResource & Report)
    // =========================================================================

    [TestMethod]
    public async Task Wave3_WebResourceAndReport_BinaryUndoRoundTrip()
    {
        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        var wrId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var created = new List<Entity>();
        var published = 0;

        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            PublishXmlRequest => new Func<OrganizationResponse>(() => { published++; return new PublishXmlResponse(); })(),
            DeleteRequest => new DeleteResponse(),
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return new EntityCollection(new List<Entity> { SysAdminRole() });
            if (q is QueryExpression qe && qe.EntityName == "webresource")
                return new EntityCollection(new List<Entity>
                {
                    new("webresource", wrId)
                    {
                        ["webresourceid"] = wrId,
                        ["name"] = "dev_/app.js",
                        ["displayname"] = "App JS",
                        ["description"] = "Main script",
                        ["webresourcetype"] = new OptionSetValue(3),
                        ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("console.log(42);")),
                        ["ismanaged"] = false
                    }
                });
            if (q is QueryExpression qe2 && qe2.EntityName == "report")
            {
                if (qe2.Criteria.Conditions.Any(c => c.AttributeName == "parentreportid"))
                    return new EntityCollection();
                return new EntityCollection(new List<Entity>
                {
                    new("report", reportId)
                    {
                        ["reportid"] = reportId,
                        ["name"] = "Sales Summary",
                        ["filename"] = "SalesSummary.rdl",
                        ["languagecode"] = 1033,
                        ["ismanaged"] = false,
                        ["reporttypecode"] = new OptionSetValue(1),
                        ["bodytext"] = "<Report><Body/></Report>"
                    }
                });
            }
            if (q is QueryExpression qe3 && qe3.EntityName == "reportentity")
                return new EntityCollection(new List<Entity> { new("reportentity", Guid.NewGuid()) { ["objecttypecode"] = "account" } });
            if (q is QueryExpression qe4 && qe4.EntityName == "reportcategory")
                return new EntityCollection(new List<Entity> { new("reportcategory", Guid.NewGuid()) { ["categorycode"] = new OptionSetValue(1) } });
            if (q is QueryExpression qe5 && qe5.EntityName == "reportvisibility")
                return new EntityCollection(new List<Entity> { new("reportvisibility", Guid.NewGuid()) { ["visibilitycode"] = new OptionSetValue(1) } });
            return new EntityCollection();
        };
        fake.OnCreate = e => { if (e.Id == Guid.Empty) e.Id = Guid.NewGuid(); created.Add(e); return e.Id; };

        // WebResource delete -> undo
        var wrTool = new ManageWebResourceTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true))
        {
            _envId = "dev",
            EnvironmentHost = "dev.crm.dynamics.com",
            _workspaceFolder = _tempDir
        };
        var delWr = await wrTool.manage_webresource_async("delete", web_resource_id: wrId.ToString("D"));
        Assert.IsFalse(delWr.IsError == true, Text(delWr));
        var wrContentBak = delWr.StructuredContent!.Value.GetProperty("backupPath").GetString()!;

        var undoWr = await wrTool.manage_webresource_async("undo", backup_path: wrContentBak);
        Assert.IsFalse(undoWr.IsError == true, Text(undoWr));
        var wrCreated = created.Single(e => e.LogicalName == "webresource");
        Assert.AreEqual(wrId, wrCreated.Id);
        Assert.AreEqual("console.log(42);", Encoding.UTF8.GetString(Convert.FromBase64String(wrCreated.GetAttributeValue<string>("content"))));
        Assert.IsTrue(published >= 1);

        // Report delete -> undo (also recreates child reportentity/reportcategory/reportvisibility!)
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://dev.crm.dynamics.com/"));
        var repTool = new ManageReportTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true), connInfo)
        {
            _envFolder = "dev",
            _workspaceFolder = _tempDir
        };
        var delRep = await repTool.manage_report(null!, "delete", report_id: reportId.ToString("D"));
        Assert.IsFalse(delRep.IsError == true, Text(delRep));
        var repMetaBak = delRep.StructuredContent!.Value.GetProperty("metaBackupPath").GetString()!;

        var undoRep = await repTool.manage_report(null!, "undo", backup_path: repMetaBak);
        Assert.IsFalse(undoRep.IsError == true, Text(undoRep));
        Assert.IsTrue(created.Any(e => e.LogicalName == "report" && e.Id == reportId));
        Assert.IsTrue(created.Any(e => e.LogicalName == "reportentity" && e.GetAttributeValue<string>("objecttypecode") == "account"));
        Assert.IsTrue(created.Any(e => e.LogicalName == "reportcategory"));
        Assert.IsTrue(created.Any(e => e.LogicalName == "reportvisibility"));
    }

    // =========================================================================
    // Wave 3: Admin (Field Security, Env Var, Solution, Connection Ref, Publisher)
    // =========================================================================

    [TestMethod]
    public async Task Wave3_Admin_FieldSecurity_EnvVar_Solution_ConnRef_Publisher_Undo()
    {
        using var fake = new FakeSdkClient();
        var created = new List<Entity>();
        var addedSolComps = new List<AddSolutionComponentRequest>();
        var associated = 0;

        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            AddSolutionComponentRequest addComp => new Func<OrganizationResponse>(() => { addedSolComps.Add(addComp); return new OrganizationResponse(); })(),
            AssociateRequest => new Func<OrganizationResponse>(() => { associated++; return new OrganizationResponse(); })(),
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q => IsRoleQuery(q) ? new EntityCollection(new List<Entity> { SysAdminRole() }) : new EntityCollection();
        fake.OnCreate = e => { if (e.Id == Guid.Empty) e.Id = Guid.NewGuid(); created.Add(e); return e.Id; };

        var conn = MakeBundle(fake);
        Task<string?> Ws() => Task.FromResult<string?>(_tempDir);

        // 1. Field Security undo -> recreates profile + permissions, NEVER reassigns users/teams
        var fspId = Guid.NewGuid();
        var fspBak = Path.Combine(_tempDir, "fsp.fieldsecurity.json");
        File.WriteAllText(fspBak, TestBackupEnvelopeHelper.Wrap("field_security", new
        {
            profileId = fspId,
            name = "Sensitive Payroll",
            description = "Payroll fields",
            permissions = new[] { new { id = Guid.NewGuid(), entityName = "contact", attributeLogicalName = "dev_ssn", canRead = 4, canCreate = 0, canUpdate = 0, canReadUnmasked = 0 } },
            users = new[] { new { id = Guid.NewGuid(), name = "Alice" } },
            teams = Array.Empty<object>()
        }, action: "delete", tool: "manage_admin", environmentHost: "dev.crm.dynamics.com"));

        var fspUndo = await FieldSecurityDelete.UndoAsync(conn, fspBak, Ws, CancellationToken.None);
        Assert.IsFalse(fspUndo.IsError == true, Text(fspUndo));
        Assert.IsTrue(created.Any(e => e.LogicalName == "fieldsecurityprofile" && e.Id == fspId));
        Assert.IsTrue(created.Any(e => e.LogicalName == "fieldpermission" && e.GetAttributeValue<string>("attributelogicalname") == "dev_ssn"));
        Assert.AreEqual(0, associated, "Field security undo must NEVER auto-reassign users/teams.");
        StringAssert.Contains(Text(fspUndo), "NOT auto-reassigned");

        // 2. Env Var undo (delete + clear + Secret clear rejected)
        var defId = Guid.NewGuid();
        var valId = Guid.NewGuid();
        var evBak = Path.Combine(_tempDir, "del.envvar.json");
        File.WriteAllText(evBak, TestBackupEnvelopeHelper.Wrap("env_var", new
        {
            action = "delete",
            definitionId = defId,
            valueId = valId,
            schemaName = "dev_ApiUrl",
            displayName = "API URL",
            type = "String",
            defaultValue = "https://default",
            currentValue = "https://dev"
        }, action: "delete", tool: "manage_admin", environmentHost: "dev.crm.dynamics.com"));

        var evTool = new ManageEnvironmentVariableTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true))
        {
            EnvironmentLabel = "dev",
            EnvironmentHost = "dev.crm.dynamics.com",
            WorkspaceFolder = _tempDir
        };
        var evUndo = await evTool.manage_environment_variable_async("undo", backup_path: evBak);
        Assert.IsFalse(evUndo.IsError == true, Text(evUndo));
        Assert.IsTrue(created.Any(e => e.LogicalName == "environmentvariabledefinition" && e.Id == defId));
        Assert.IsTrue(created.Any(e => e.LogicalName == "environmentvariablevalue" && e.GetAttributeValue<string>("value") == "https://dev"));

        var secretClearBak = Path.Combine(_tempDir, "secret-clear.envvar.json");
        File.WriteAllText(secretClearBak, TestBackupEnvelopeHelper.Wrap("env_var", new
        {
            action = "clear",
            definitionId = defId,
            schemaName = "dev_SecretKey",
            type = "Secret",
            currentValue = "***MASKED***"
        }, action: "clear", tool: "manage_admin", environmentHost: "dev.crm.dynamics.com"));
        var secretClearUndo = await evTool.manage_environment_variable_async("undo", backup_path: secretClearBak);
        Assert.IsTrue(secretClearUndo.IsError == true);
        StringAssert.Contains(Text(secretClearUndo), "Secret");

        // 3. Solution undo -> recreates solution + AddSolutionComponentRequest
        var solId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var compObjId = Guid.NewGuid();
        var solBak = Path.Combine(_tempDir, "sol.solution-manifest.json");
        File.WriteAllText(solBak, TestBackupEnvelopeHelper.Wrap("solution", new
        {
            solutionId = solId,
            uniqueName = "dev_core",
            displayName = "Dev Core",
            version = "1.2.3.4",
            publisherId = pubId,
            components = new[] { new { componentType = 60, objectId = compObjId, rootComponentBehavior = 0 } }
        }, action: "delete", tool: "manage_admin", environmentHost: "dev.crm.dynamics.com"));

        var solUndo = await SolutionManagement.RunAsync(conn, "undo", null, Payload(new JsonObject { ["backup_path"] = solBak }), Ws, null, CancellationToken.None);
        Assert.IsFalse(solUndo.IsError == true, Text(solUndo));
        Assert.IsTrue(created.Any(e => e.LogicalName == "solution" && e.Id == solId));
        Assert.IsTrue(addedSolComps.Any(r => r.ComponentId == compObjId && r.ComponentType == 60));

        // 4. Connection Reference undo
        var crId = Guid.NewGuid();
        var crBak = Path.Combine(_tempDir, "cr.connectionref.json");
        File.WriteAllText(crBak, TestBackupEnvelopeHelper.Wrap("connection_ref", new
        {
            connectionReference = new { id = crId, logicalName = "dev_sharedmail", displayName = "Shared Mail", connectorId = "/providers/Microsoft.PowerApps/apis/shared_office365", connectionId = "conn-1" }
        }, action: "delete", tool: "manage_admin", environmentHost: "dev.crm.dynamics.com"));
        var crUndo = await ConnectionReferenceOperations.RunAsync(conn, "undo", null, null, Payload(new JsonObject { ["backup_path"] = crBak }), null, Ws, CancellationToken.None);
        Assert.IsFalse(crUndo.IsError == true, Text(crUndo));
        Assert.IsTrue(created.Any(e => e.LogicalName == "connectionreference" && e.Id == crId));

        // 5. Publisher undo
        var pubBak = Path.Combine(_tempDir, "pub.publisher.json");
        File.WriteAllText(pubBak, TestBackupEnvelopeHelper.Wrap("publisher", new
        {
            publisher = new { publisherId = pubId, uniqueName = "contosodev", displayName = "Contoso Dev", prefix = "cnt", optionValuePrefix = 20000 }
        }, action: "delete", tool: "manage_admin", environmentHost: "dev.crm.dynamics.com"));
        var pubUndo = await PublisherManagement.RunAsync(conn, "undo", null, Payload(new JsonObject { ["backup_path"] = pubBak }), null, Ws, CancellationToken.None);
        Assert.IsFalse(pubUndo.IsError == true, Text(pubUndo));
        Assert.IsTrue(created.Any(e => e.LogicalName == "publisher" && e.Id == pubId && e.GetAttributeValue<string>("customizationprefix") == "cnt"));
    }

    // =========================================================================
    // Wave 4: Commanding, Logic (Custom API + Flow/Workflow/BR + BPF blocked), Schema (Key, Choice, Column)
    // =========================================================================

    [TestMethod]
    public async Task Wave4_Command_And_CustomApi_And_Automation_Undo()
    {
        using var fake = new FakeSdkClient();
        var created = new List<Entity>();
        fake.OnExecute = req => req switch
        {
            PublishXmlRequest => new PublishXmlResponse(),
            _ => new OrganizationResponse()
        };
        fake.OnCreate = e => { if (e.Id == Guid.Empty) e.Id = Guid.NewGuid(); created.Add(e); return e.Id; };

        var conn = MakeBundle(fake);
        Task<string?> Ws() => Task.FromResult<string?>(_tempDir);

        // 1. Command undo (child stored before parent in backup -> recreated parent first!)
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();
        var cmdBak = Path.Combine(_tempDir, "cmd.command.json");
        File.WriteAllText(cmdBak, TestBackupEnvelopeHelper.Wrap("command", new
        {
            rootCommandId = parentId,
            commands = new object[]
            {
                new { id = childId, name = "child", buttonLabelText = "Child Item", parentAppActionId = parentId, location = 0, type = 0, contextValue = "account" },
                new { id = parentId, name = "parent", buttonLabelText = "Parent Flyout", location = 0, type = 2, contextValue = "account" }
            },
            exclusiveRules = new[] { new { id = ruleId, name = "Rule1", uniqueName = "dev_rule1", type = 0, rule = "<Rule/>" } }
        }, action: "delete", tool: "manage_commanding", environmentHost: "dev.crm.dynamics.com"));

        var cmdTool = new ManageCommandTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true))
        {
            EnvironmentHost = "dev.crm.dynamics.com",
            WorkspaceFolder = _tempDir
        };
        var cmdUndo = await cmdTool.manage_command_async("undo", backup_path: cmdBak);
        Assert.IsFalse(cmdUndo.IsError == true, Text(cmdUndo));
        var appActions = created.Where(e => e.LogicalName == "appaction").ToList();
        Assert.AreEqual(2, appActions.Count);
        Assert.AreEqual(parentId, appActions[0].Id, "Parent appaction must be created before child.");
        Assert.AreEqual(childId, appActions[1].Id);
        Assert.IsTrue(created.Any(e => e.LogicalName == "appactionrule" && e.Id == ruleId));

        // 2. Custom API undo
        var apiId = Guid.NewGuid();
        var apiBak = Path.Combine(_tempDir, "api.customapi.json");
        File.WriteAllText(apiBak, TestBackupEnvelopeHelper.Wrap("custom_api", new
        {
            customApiId = apiId,
            uniqueName = "dev_CalcTax",
            displayName = "Calc Tax",
            bindingType = 0,
            isFunction = true,
            requestParameters = new[] { new { id = Guid.NewGuid(), uniqueName = "Amount", name = "Amount", displayName = "Amount", type = 2, isOptional = false } },
            responseProperties = new[] { new { id = Guid.NewGuid(), uniqueName = "Tax", name = "Tax", displayName = "Tax", type = 2 } }
        }, action: "delete", tool: "manage_logic", environmentHost: "dev.crm.dynamics.com"));

        var apiTool = new ManageCustomApiTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true))
        {
            EnvironmentHost = "dev.crm.dynamics.com",
            WorkspaceFolder = _tempDir
        };
        var apiUndo = await apiTool.manage_custom_api_async("undo", backup_path: apiBak);
        Assert.IsFalse(apiUndo.IsError == true, Text(apiUndo));
        Assert.IsTrue(created.Any(e => e.LogicalName == "customapi" && e.Id == apiId));
        Assert.IsTrue(created.Any(e => e.LogicalName == "customapirequestparameter" && e.GetAttributeValue<string>("uniquename") == "Amount"));
        Assert.IsTrue(created.Any(e => e.LogicalName == "customapiresponseproperty" && e.GetAttributeValue<string>("uniquename") == "Tax"));

        // 3. Flow undo -> Draft state (statecode=0); BPF undo -> explicitly rejected!
        var flowId = Guid.NewGuid();
        var flowBak = Path.Combine(_tempDir, "flow.flow.json");
        File.WriteAllText(flowBak, TestBackupEnvelopeHelper.Wrap("flow", new
        {
            workflowId = flowId,
            name = "Auto Notify",
            category = 5,
            primaryEntity = "none",
            clientData = "{\"properties\":{}}"
        }, action: "delete", tool: "manage_logic", environmentHost: "dev.crm.dynamics.com"));

        var flowUndo = await AutomationDelete.UndoAsync(conn, "flow", flowBak, Ws, CancellationToken.None);
        Assert.IsFalse(flowUndo.IsError == true, Text(flowUndo));
        var wfCreated = created.Single(e => e.LogicalName == "workflow" && e.Id == flowId);
        Assert.AreEqual(0, wfCreated.GetAttributeValue<OptionSetValue>("statecode").Value, "Restored flow must be in Draft state.");

        var bpfUndo = await AutomationDelete.UndoAsync(conn, "bpf", flowBak, Ws, CancellationToken.None);
        Assert.IsTrue(bpfUndo.IsError == true);
        StringAssert.Contains(Text(bpfUndo), "NOT supported for Business Process Flows");
    }

    [TestMethod]
    public async Task Wave4_Schema_Key_Choice_ColumnOptions_Undo_And_EnrichedSnapshots()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        bool failPublish = false;
        fake.OnExecute = req =>
        {
            executed.Add(req);
            return req switch
            {
                CreateEntityKeyRequest => new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = Guid.NewGuid() } },
                CreateOptionSetRequest => new CreateOptionSetResponse(),
                InsertOptionValueRequest => new InsertOptionValueResponse { Results = { ["NewOptionValue"] = 100000001 } },
                UpdateOptionValueRequest => new UpdateOptionValueResponse(),
                RetrieveEntityRequest table => TestMetadata.PublishedTable(table),
                PublishXmlRequest when failPublish => throw new InvalidOperationException("Publish fault"),
                PublishXmlRequest => new PublishXmlResponse(),
                _ => new OrganizationResponse()
            };
        };

        var conn = MakeBundle(fake);
        Task<string> Ws() => Task.FromResult(_tempDir);

        // 1. Alternate Key undo -> CreateEntityKeyRequest
        var keyBak = Path.Combine(_tempDir, "key.key.json");
        File.WriteAllText(keyBak, TestBackupEnvelopeHelper.Wrap("key", new
        {
            entityName = "account",
            logicalName = "dev_erpcode_key",
            schemaName = "dev_ErpCode_Key",
            displayName = "ERP Code Key",
            keyAttributes = new[] { "dev_erpcode" }
        }, action: "delete", tool: "manage_schema", environmentHost: "dev.crm.dynamics.com"));

        var keyUndo = await ManageEntityKeyTool.RunAsync(conn, "undo", null, null, null, Payload(new JsonObject { ["backup_path"] = keyBak }), CancellationToken.None, null, Ws);
        Assert.IsFalse(keyUndo.IsError == true, Text(keyUndo));
        Assert.IsTrue(executed.OfType<CreateEntityKeyRequest>().Any(r => r.EntityName == "account" && r.EntityKey.SchemaName == "dev_ErpCode_Key"));

        // 2. Choice undo (delete -> CreateOptionSetRequest, remove_options -> InsertOptionValueRequest)
        var choiceTool = new ManageChoiceTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true))
        {
            EnvironmentHost = "dev.crm.dynamics.com",
            WorkspaceFolder = _tempDir
        };
        var choiceDelBak = Path.Combine(_tempDir, "del.choice.json");
        File.WriteAllText(choiceDelBak, TestBackupEnvelopeHelper.Wrap("choice", new
        {
            name = "dev_priority",
            displayName = "Priority",
            options = new[] { new { value = 100000000, label = "High", color = "#FF0000" } }
        }, action: "delete", tool: "manage_schema", environmentHost: "dev.crm.dynamics.com"));
        var choiceDelUndo = await choiceTool.manage_choice_async("undo", backup_path: choiceDelBak);
        Assert.IsFalse(choiceDelUndo.IsError == true, Text(choiceDelUndo));
        Assert.IsTrue(executed.OfType<CreateOptionSetRequest>().Any(r => r.OptionSet.Name == "dev_priority"));

        var choiceRemBak = Path.Combine(_tempDir, "remove-options.choice.json");
        File.WriteAllText(choiceRemBak, TestBackupEnvelopeHelper.Wrap("choice", new
        {
            optionSetName = "dev_priority",
            removedOptions = new[] { new { value = 100000001, label = "Low", color = "#00FF00" } }
        }, action: "remove_options", tool: "manage_schema", environmentHost: "dev.crm.dynamics.com"));
        var choiceRemUndo = await choiceTool.manage_choice_async("undo", backup_path: choiceRemBak);
        Assert.IsFalse(choiceRemUndo.IsError == true, Text(choiceRemUndo));
        Assert.IsTrue(executed.OfType<InsertOptionValueRequest>().Any(r => r.OptionSetName == "dev_priority" && r.Value == 100000001));

        // 3. Column delete_options undo -> InsertOptionValueRequest; delete.column.json rejected cleanly
        var colTool = new ManageColumnTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true), null)
        {
            _environmentHost = "dev.crm.dynamics.com",
            _workspaceFolder = _tempDir
        };
        var colOptBak = Path.Combine(_tempDir, "delete-options.column.json");
        File.WriteAllText(colOptBak, TestBackupEnvelopeHelper.Wrap("column", new
        {
            entityName = "account",
            attributeName = "dev_tier",
            deletedOptions = new[] { new { value = 100000002, label = "Gold", color = "#FFD700" } }
        }, action: "delete_options", tool: "manage_schema", environmentHost: "dev.crm.dynamics.com"));
        var colOptUndo = colTool.HandleUndoOptions(colOptBak, "");
        Assert.IsFalse(colOptUndo.IsError == true, Text(colOptUndo));
        Assert.IsTrue(executed.OfType<InsertOptionValueRequest>().Any(r => r.EntityLogicalName == "account" && r.AttributeLogicalName == "dev_tier"));

        var schema = new ManageSchemaTool(Infrastructure.DraftFixture.Resolver(conn));
        foreach (var (resource, backup) in new[] { ("choice", choiceDelBak), ("choice", choiceRemBak), ("column", colOptBak) })
        {
            foreach (var (publish, fail) in new (bool? Publish, bool Fail)[] { (null, false), (true, false), (false, false), (true, true) })
            {
                executed.Clear();
                failPublish = fail;
                var payload = new JsonObject { ["backup_path"] = backup };
                if (publish.HasValue) payload["publish"] = publish.Value;
                var restored = await schema.InvokeAsync(resource: resource, action: "undo", payload: payload);
                Assert.IsFalse(restored.IsError == true, Text(restored));
                var data = restored.StructuredContent!.Value;
                Assert.AreEqual(fail ? "undone_publish_failed" : "undone", data.GetProperty("status").GetString(), $"{backup}, publish={publish}, fail={fail}: {string.Join(", ", executed.Select(r => r.RequestName))}");
                Assert.AreEqual(publish != false && !fail, data.GetProperty("published").GetBoolean());
                Assert.AreEqual(publish == false ? 0 : 1, executed.OfType<PublishXmlRequest>().Count());
                Assert.AreEqual(publish == false, Text(restored).Contains("Publish skipped"));
            }
        }

        var colDelBak = Path.Combine(_tempDir, "delete.column.json");
        File.WriteAllText(colDelBak, TestBackupEnvelopeHelper.Wrap("column", new { entityName = "account", logicalName = "dev_old" },
            action: "delete", tool: "manage_schema", environmentHost: "dev.crm.dynamics.com", undoSupported: false));
        var colDelUndo = colTool.HandleUndoOptions(colDelBak, "");
        Assert.IsTrue(colDelUndo.IsError == true);
        StringAssert.Contains(Text(colDelUndo), "only supports local option-removal backups");
    }

    [TestMethod]
    public async Task Wave4_EnrichedColumnAndTableDeleteSnapshots_ContainFullMetadata()
    {
        using var fake = new FakeSdkClient();
        var colMetaId = Guid.NewGuid();
        var tblMetaId = Guid.NewGuid();

        static void SetProp(object target, string name, object? value) =>
            target.GetType().GetProperty(name)!.SetValue(target, value);

        var picklistCol = new PicklistAttributeMetadata
        {
            MetadataId = colMetaId,
            LogicalName = "dev_status",
            SchemaName = "dev_Status",
            DisplayName = new Label("Custom Status", 1033),
            DefaultFormValue = 100000000,
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new OptionMetadata(new Label("Open", 1033), 100000000) { Color = "#00FF00" },
                new OptionMetadata(new Label("Closed", 1033), 100000001) { Color = "#FF0000" }
            }) { IsGlobal = false }
        };
        SetProp(picklistCol, nameof(AttributeMetadata.IsCustomAttribute), true);
        SetProp(picklistCol, nameof(AttributeMetadata.IsManaged), false);

        var entityMeta = new EntityMetadata
        {
            MetadataId = tblMetaId,
            LogicalName = "dev_project",
            SchemaName = "dev_Project",
            DisplayName = new Label("Project", 1033)
        };
        SetProp(entityMeta, nameof(EntityMetadata.IsCustomEntity), true);
        SetProp(entityMeta, nameof(EntityMetadata.IsManaged), false);
        SetProp(entityMeta, nameof(EntityMetadata.IsIntersect), false);
        SetProp(entityMeta, nameof(EntityMetadata.PrimaryIdAttribute), "dev_projectid");
        SetProp(entityMeta, nameof(EntityMetadata.PrimaryNameAttribute), "dev_name");
        SetProp(entityMeta, nameof(EntityMetadata.Attributes), new AttributeMetadata[] { picklistCol });
        SetProp(entityMeta, nameof(EntityMetadata.Keys), new[]
        {
            new EntityKeyMetadata { LogicalName = "dev_code_key", SchemaName = "dev_Code_Key", KeyAttributes = new[] { "dev_code" } }
        });
        var rel = new OneToManyRelationshipMetadata { SchemaName = "dev_project_task", ReferencedEntity = "dev_project", ReferencingEntity = "task", ReferencingAttribute = "dev_projectid" };
        SetProp(rel, nameof(RelationshipMetadataBase.IsCustomRelationship), true);
        SetProp(entityMeta, nameof(EntityMetadata.OneToManyRelationships), new[] { rel });

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            DeleteAttributeRequest => new DeleteAttributeResponse(),
            DeleteEntityRequest => new DeleteEntityResponse(),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => new OrganizationResponse()
        };

        var conn = MakeBundle(fake);
        Task<string> Ws() => Task.FromResult(_tempDir);

        // Enriched column delete snapshot
        var colDel = await ColumnDeleteOperation.RunAsync(conn, "dev_project", "dev_status", Payload(), null, CancellationToken.None, Ws);
        Assert.IsFalse(colDel.IsError == true, Text(colDel));
        var colBak = colDel.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        using var colDoc = JsonDocument.Parse(File.ReadAllText(colBak));
        Assert.IsFalse(colDoc.RootElement.GetProperty("undoSupported").GetBoolean());
        var colData = colDoc.RootElement.GetProperty("data");
        Assert.AreEqual(100000000, colData.GetProperty("defaultFormValue").GetInt32());
        Assert.AreEqual(2, colData.GetProperty("options").GetArrayLength());

        // Enriched table delete snapshot
        var tblDel = await TableDeleteOperation.RunAsync(conn, "dev_project", null, Payload(),
            (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new System.Collections.Generic.Dictionary<string, JsonElement>
                {
                    ["confirmDeleteTable"] = JsonSerializer.SerializeToElement(true),
                    ["confirmTableName"] = JsonSerializer.SerializeToElement("dev_project")
                }
            }), CancellationToken.None, Ws);
        Assert.IsFalse(tblDel.IsError == true, Text(tblDel));
        var tblBak = tblDel.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        using var tblDoc = JsonDocument.Parse(File.ReadAllText(tblBak));
        Assert.IsFalse(tblDoc.RootElement.GetProperty("undoSupported").GetBoolean());
        var tblData = tblDoc.RootElement.GetProperty("data");
        Assert.AreEqual(1, tblData.GetProperty("customColumns").GetArrayLength());
        Assert.AreEqual(1, tblData.GetProperty("alternateKeys").GetArrayLength());
        Assert.AreEqual(1, tblData.GetProperty("customRelationships").GetArrayLength());
    }
}
