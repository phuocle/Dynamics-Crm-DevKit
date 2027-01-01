using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp;

[TestClass]
public sealed class McpDeleteUndoStageATests
{
    private string _tempDir = "";
    private IDisposable _cwdScope = null!;

    private const string ValidFormXml =
        "<form><tabs><tab name=\"tab_general\" id=\"{D2B7AB0D-AD02-4B3E-9C61-C72D8D9F2A11}\" showlabel=\"true\" locklevel=\"0\" expanded=\"true\"><labels><label description=\"General\" languagecode=\"1033\" /></labels><columns><column width=\"100%\"><sections><section name=\"general_section\" id=\"{1D3C5F62-9A44-4B7F-8E1B-6C7B54B0A331}\" showlabel=\"false\" locklevel=\"0\" columns=\"1\" labelwidth=\"115\"><labels><label description=\"General\" languagecode=\"1033\" /></labels><rows /></section></sections></column></columns></tab></tabs></form>";

    private const string ValidDashboardXml =
        "<form><tabs><tab showlabel=\"false\" verticallayout=\"true\" id=\"{11111111-1111-1111-1111-111111111111}\"><labels><label description=\"Tab\" languagecode=\"1033\" /></labels><columns><column width=\"100%\"><sections><section showlabel=\"false\" showbar=\"false\" columns=\"111\" id=\"{22222222-2222-2222-2222-222222222222}\"><labels><label description=\"Section\" languagecode=\"1033\" /></labels><rows><row><cell id=\"{33333333-3333-3333-3333-333333333333}\"><labels><label description=\"\" languagecode=\"1033\" /></labels></cell></row></rows></section></sections></column></columns></tab></tabs></form>";

    [TestInitialize]
    public void Init()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devkit_stagea_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _cwdScope = DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.WorkspaceFolderHelper.OverrideCurrentDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _cwdScope?.Dispose();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static string Text(CallToolResult r) =>
        r.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, string envHost = "dev.crm.dynamics.com", bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri($"https://{envHost}/"));
        return new ConnectionBundle("dev", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload MakePayload(JsonObject? obj = null) =>
        McpPayload.From(obj);

    // =========================================================================
    // 1. Cross-Environment Hard-Block (Envelope v2 + View XML comments)
    // =========================================================================

    [TestMethod]
    public void CrossEnvironmentGuard_HardBlocksMismatchedHost_AndAllowsSameHost()
    {
        var path = Path.Combine(_tempDir, "test.formxml.json");
        File.WriteAllText(path, TestBackupEnvelopeHelper.Wrap("form", new { formId = Guid.NewGuid().ToString(), formxml = ValidFormXml },
            environmentHost: "dev-org.crm.dynamics.com"));

        // Mismatched host -> hard blocked with blocked_cross_environment
        var (blockedLoaded, blockedErr) = McpUndoPipeline.LoadEnvelope(
            path, _tempDir, expectedResource: "form", currentEnvironmentHost: "prod-org.crm.dynamics.com");
        Assert.IsNull(blockedLoaded);
        Assert.IsNotNull(blockedErr);
        Assert.IsTrue(blockedErr!.IsError == true);
        StringAssert.Contains(Text(blockedErr), "Cross-environment undo blocked");
        var detail = blockedErr.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("blocked_cross_environment", detail.GetProperty("status").GetString());
        Assert.AreEqual("dev-org.crm.dynamics.com", detail.GetProperty("backupEnvironmentHost").GetString());
        Assert.AreEqual("prod-org.crm.dynamics.com", detail.GetProperty("currentEnvironmentHost").GetString());

        // Missing backup host when current host is known -> fail-closed
        var noHostPath = Path.Combine(_tempDir, "nohost.formxml.json");
        File.WriteAllText(noHostPath, TestBackupEnvelopeHelper.Wrap("form", new { formId = Guid.NewGuid().ToString(), formxml = ValidFormXml },
            environmentHost: null));
        var (_, noHostErr) = McpUndoPipeline.LoadEnvelope(
            noHostPath, _tempDir, expectedResource: "form", currentEnvironmentHost: "prod-org.crm.dynamics.com");
        Assert.IsNotNull(noHostErr);
        Assert.AreEqual("blocked_cross_environment", noHostErr!.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());

        // Exact same host (case-insensitive) -> succeeds
        var (okLoaded, okErr) = McpUndoPipeline.LoadEnvelope(
            path, _tempDir, expectedResource: "form", currentEnvironmentHost: "DEV-ORG.crm.dynamics.com");
        Assert.IsNull(okErr);
        Assert.IsNotNull(okLoaded);
    }

    // =========================================================================
    // 2. Clean Break: 'restore' rejected for role & deleted
    // =========================================================================

    [TestMethod]
    public async Task CleanBreak_RestoreActionRejected_OnRoleAndDeletedRecords()
    {
        using var fake = new FakeSdkClient();
        var roleTool = new ManageRoleTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true));
        var roleRes = await roleTool.manage_role(null!, action: "restore", backup_path: "x.role.json");
        Assert.IsTrue(roleRes.IsError == true);
        StringAssert.Contains(Text(roleRes), "Invalid action 'restore'");

        var delTool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false), null);
        var delRes = delTool.manage_deleted_records(action: "restore", entity_name: "account", record_id: Guid.NewGuid().ToString());
        Assert.IsTrue(delRes.IsError == true);
        StringAssert.Contains(Text(delRes), "Invalid action 'restore'");
    }

    // =========================================================================
    // 3. System Dashboard & Power BI Dashboard Delete -> Undo round-trip
    // =========================================================================

    [TestMethod]
    public async Task Dashboard_SystemAndPowerBi_DeleteThenUndo_RecreatesWithOriginalGuid()
    {
        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        var sysDashId = Guid.NewGuid();
        var pbiDashId = Guid.NewGuid();
        var store = new Dictionary<Guid, Entity>
        {
            [sysDashId] = new Entity("systemform", sysDashId)
            {
                ["formid"] = sysDashId,
                ["name"] = "Executive Dashboard",
                ["description"] = "Exec overview",
                ["type"] = new OptionSetValue(0),
                ["objecttypecode"] = "none",
                ["formxml"] = ValidDashboardXml,
                ["isdefault"] = false,
                ["ismanaged"] = false,
                ["isdesktopenabled"] = true,
                ["istabletenabled"] = true
            },
            [pbiDashId] = new Entity("powerbidashboard", pbiDashId)
            {
                ["powerbidashboardid"] = pbiDashId,
                ["name"] = "Sales PowerBI",
                ["description"] = "PBI desc",
                ["groupid"] = "grp-123",
                ["dashboardid"] = "dash-456",
                ["embedurl"] = "https://app.powerbi.com/embed"
            }
        };

        var adminRoleId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = { ["EntityCollection"] = new EntityCollection() }
            },
            PublishXmlRequest => new PublishXmlResponse(),
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = query =>
        {
            var entityName = query is QueryExpression qe ? qe.EntityName : "";
            if (query is FetchExpression fe && fe.Query.Contains("role", StringComparison.OrdinalIgnoreCase))
                entityName = "role";
            if (entityName == "role")
            {
                return new EntityCollection(new List<Entity>
                {
                    new("role", adminRoleId)
                    {
                        ["name"] = "System Administrator",
                        ["roletemplateid"] = new EntityReference("roletemplate", new Guid("627090ff-40a3-4053-8790-584edc5be201"))
                    }
                });
            }
            if (entityName == "systemform")
            {
                var matching = store.Values.Where(e => e.LogicalName == "systemform").ToList();
                return new EntityCollection(matching);
            }
            if (entityName == "powerbidashboard")
            {
                var matching = store.Values.Where(e => e.LogicalName == "powerbidashboard").ToList();
                return new EntityCollection(matching);
            }
            return new EntityCollection();
        };
        fake.OnDelete = (_, id) => store.Remove(id);
        fake.OnCreate = entity =>
        {
            var id = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
            entity.Id = id;
            store[id] = entity;
            return id;
        };

        var conn = MakeBundle(fake);
        Task<string> ResolveWs() => Task.FromResult(_tempDir);

        // A. System dashboard delete -> undo
        var delSys = await ManageDashboardTool.RunAsync(conn, "delete", null, sysDashId.ToString("D"), null, null, MakePayload(), ResolveWs, CancellationToken.None);
        Assert.IsFalse(delSys.IsError == true, Text(delSys));
        var sysBackup = delSys.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        Assert.IsFalse(store.ContainsKey(sysDashId));

        // Cross-env check: different host is blocked!
        var prodConn = MakeBundle(fake, envHost: "prod.crm.dynamics.com");
        var blockedSys = await ManageDashboardTool.RunAsync(prodConn, "undo", null, null, null, null,
            MakePayload(new JsonObject { ["backup_path"] = sysBackup }), ResolveWs, CancellationToken.None);
        Assert.IsTrue(blockedSys.IsError == true);
        Assert.AreEqual("blocked_cross_environment", blockedSys.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());

        // Same host -> recreates with original GUID
        var undoSys = await ManageDashboardTool.RunAsync(conn, "undo", null, null, null, null,
            MakePayload(new JsonObject { ["backup_path"] = sysBackup }), ResolveWs, CancellationToken.None);
        Assert.IsFalse(undoSys.IsError == true, Text(undoSys));
        Assert.IsTrue(store.ContainsKey(sysDashId));
        Assert.AreEqual("Executive Dashboard", store[sysDashId].GetAttributeValue<string>("name"));

        // B. Power BI dashboard is explicitly unsupported (removed in MCP-005 / a23cc6d7e)
        var delPbi = await ManageDashboardTool.RunAsync(conn, "delete", null, pbiDashId.ToString("D"), null, null,
            MakePayload(new JsonObject { ["kind"] = "powerbi" }), ResolveWs, CancellationToken.None);
        Assert.IsTrue(delPbi.IsError == true);
        StringAssert.Contains(Text(delPbi), "does not support");
    }

    // =========================================================================
    // 4. App Delete -> Undo recreates appmodule + sitemap + components + roles + settings
    // =========================================================================

    [TestMethod]
    public async Task App_DeleteThenUndo_RecreatesAppWithSiteMapComponentsRolesAndSettings()
    {
        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        var appId = Guid.NewGuid();
        var appUniqueId = Guid.NewGuid();
        var siteMapId = Guid.NewGuid();
        var viewId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var settingDefId = Guid.NewGuid();
        var addedComponents = new List<EntityReference>();
        var createdEntities = new List<Entity>();
        var associatedRoles = new List<EntityReference>();
        var appDeleted = false;
        var siteMapDeleted = false;

        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "appmodule" && id == appId && !appDeleted)
            {
                return new Entity("appmodule", appId)
                {
                    ["appmoduleid"] = appId,
                    ["appmoduleidunique"] = appUniqueId,
                    ["name"] = "Sales Hub Custom",
                    ["uniquename"] = "dev_saleshub",
                    ["description"] = "Custom app desc",
                    ["ismanaged"] = false,
                    ["clienttype"] = 4,
                    ["formfactor"] = 1,
                    ["navigationtype"] = new OptionSetValue(0)
                };
            }
            if (entity == "sitemap" && id == siteMapId && !siteMapDeleted)
            {
                return new Entity("sitemap", siteMapId)
                {
                    ["sitemapid"] = siteMapId,
                    ["sitemapname"] = "Sales Hub Custom",
                    ["sitemapnameunique"] = "dev_saleshub",
                    ["ismanaged"] = false,
                    ["sitemapxml"] = "<SiteMap><Area Id=\"area_1\"><Group Id=\"grp_1\"><SubArea Id=\"sa_1\" Entity=\"account\"/></Group></Area></SiteMap>"
                };
            }
            throw new InvalidOperationException($"Not found: {entity} {id}");
        };
        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "role")
                    return new EntityCollection(new List<Entity>
                    {
                        new("role", Guid.NewGuid())
                        {
                            ["name"] = "System Administrator",
                            ["roletemplateid"] = new EntityReference("roletemplate", new Guid("627090ff-40a3-4053-8790-584edc5be201"))
                        }
                    });
                if (qe.EntityName == "appmodule" && !appDeleted)
                {
                    return new EntityCollection(new List<Entity>
                    {
                        new("appmodule", appId)
                        {
                            ["appmoduleid"] = appId,
                            ["appmoduleidunique"] = appUniqueId,
                            ["name"] = "Sales Hub Custom",
                            ["uniquename"] = "dev_saleshub",
                            ["description"] = "Custom app desc",
                            ["ismanaged"] = false,
                            ["clienttype"] = 4,
                            ["formfactor"] = 1,
                            ["navigationtype"] = new OptionSetValue(0)
                        }
                    });
                }
                if (qe.EntityName == "appmodulecomponent" && !appDeleted)
                {
                    var isSharedCheck = qe.Criteria.Conditions.Any(c => c.AttributeName == "objectid");
                    if (isSharedCheck)
                        return new EntityCollection(); // exclusive sitemap (no other app references it)
                    return new EntityCollection(new List<Entity>
                    {
                        new("appmodulecomponent", Guid.NewGuid())
                        {
                            ["appmoduleidunique"] = new EntityReference("appmodule", appUniqueId),
                            ["componenttype"] = new OptionSetValue(62),
                            ["objectid"] = siteMapId
                        },
                        new("appmodulecomponent", Guid.NewGuid())
                        {
                            ["appmoduleidunique"] = new EntityReference("appmodule", appUniqueId),
                            ["componenttype"] = new OptionSetValue(26),
                            ["objectid"] = viewId
                        }
                    });
                }
                if (qe.EntityName == "appmoduleroles" && !appDeleted)
                {
                    return new EntityCollection(new List<Entity>
                    {
                        new("appmoduleroles", Guid.NewGuid()) { ["roleid"] = roleId, ["appmoduleid"] = appId }
                    });
                }
                if (qe.EntityName == "appsetting" && !appDeleted)
                {
                    return new EntityCollection(new List<Entity>
                    {
                        new("appsetting", Guid.NewGuid())
                        {
                            ["uniquename"] = "dev_setting1",
                            ["value"] = "true",
                            ["settingdefinitionid"] = new EntityReference("settingdefinition", settingDefId)
                        }
                    });
                }
                if (qe.EntityName == "sitemap")
                    return siteMapDeleted ? new EntityCollection() : new EntityCollection(new List<Entity>
                    {
                        new("sitemap", siteMapId)
                        {
                            ["sitemapid"] = siteMapId,
                            ["sitemapname"] = "Sales Hub Custom",
                            ["sitemapnameunique"] = "dev_saleshub",
                            ["ismanaged"] = false,
                            ["sitemapxml"] = "<SiteMap><Area Id=\"area_1\"><Group Id=\"grp_1\"><SubArea Id=\"sa_1\" Entity=\"account\"/></Group></Area></SiteMap>"
                        }
                    });
            }
            return new EntityCollection();
        };
        fake.OnDelete = (entity, id) =>
        {
            if (entity == "appmodule" && id == appId) appDeleted = true;
            if (entity == "sitemap" && id == siteMapId) siteMapDeleted = true;
        };
        fake.OnCreate = entity =>
        {
            var id = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
            entity.Id = id;
            createdEntities.Add(entity);
            return id;
        };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = { ["EntityCollection"] = new EntityCollection() }
            },
            AddAppComponentsRequest addReq => new Func<OrganizationResponse>(() =>
            {
                addedComponents.AddRange(addReq.Components);
                return new OrganizationResponse();
            })(),
            AssociateRequest assocReq => new Func<OrganizationResponse>(() =>
            {
                associatedRoles.AddRange(assocReq.RelatedEntities);
                return new OrganizationResponse();
            })(),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => new OrganizationResponse()
        };

        var tool = new ManageAppTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true))
        {
            _envFolder = "dev",
            _environmentHost = "dev.crm.dynamics.com"
        };

        var del = await tool.manage_app(null!, action: "delete", app: appId.ToString("D"));
        Assert.IsFalse(del.IsError == true, Text(del));
        var backupPath = del.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));

        // Simulate sitemap also deleted so undo must recreate both appmodule and sitemap
        siteMapDeleted = true;

        var undo = await tool.manage_app(null!, action: "undo", backup_path: backupPath);
        Assert.IsFalse(undo.IsError == true, Text(undo));
        Assert.IsTrue(createdEntities.Any(e => e.LogicalName == "appmodule" && e.Id == appId));
        Assert.IsTrue(createdEntities.Any(e => e.LogicalName == "sitemap"));
        Assert.IsTrue(createdEntities.Any(e => e.LogicalName == "appsetting" && e.GetAttributeValue<string>("value") == "true"));
        Assert.IsTrue(addedComponents.Any(c => c.LogicalName == "savedquery" && c.Id == viewId));
        Assert.IsTrue(associatedRoles.Any(r => r.LogicalName == "role" && r.Id == roleId));
    }

    // =========================================================================
    // 5. Discarded backup paths fixed: webresource delete returns metaBackupPath
    // =========================================================================

    [TestMethod]
    public async Task WebResource_Delete_ReturnsBothContentBackupPathAndMetaBackupPath()
    {
        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        var wrId = Guid.NewGuid();
        var deleted = false;
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = { ["EntityCollection"] = new EntityCollection() }
            },
            PublishXmlRequest => new PublishXmlResponse(),
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "role")
                return new EntityCollection(new List<Entity> { new("role", Guid.NewGuid()) { ["name"] = "System Administrator" } });
            if (query is QueryExpression qe2 && qe2.EntityName == "webresource" && !deleted)
            {
                return new EntityCollection(new List<Entity>
                {
                    new("webresource", wrId)
                    {
                        ["webresourceid"] = wrId,
                        ["name"] = "dev_/scripts/test.js",
                        ["displayname"] = "Test JS",
                        ["webresourcetype"] = new OptionSetValue(3),
                        ["content"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("console.log('hi');")),
                        ["ismanaged"] = false
                    }
                });
            }
            return new EntityCollection();
        };
        fake.OnDelete = (_, _) => deleted = true;

        var tool = new ManageWebResourceTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true));

        var del = await tool.manage_webresource_async(action: "delete", web_resource_id: "dev_/scripts/test.js");
        Assert.IsFalse(del.IsError == true, Text(del));
        var data = del.StructuredContent!.Value;
        var backupPath = data.GetProperty("backupPath").GetString()!;
        var metaBackupPath = data.GetProperty("metaBackupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));
        Assert.IsTrue(File.Exists(metaBackupPath));
        StringAssert.EndsWith(metaBackupPath, ".meta.json");
    }
}
