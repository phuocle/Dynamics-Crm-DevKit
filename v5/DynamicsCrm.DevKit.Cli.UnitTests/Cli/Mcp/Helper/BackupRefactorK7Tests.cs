using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using FakeXrmEasy.Abstractions;
using FakeXrmEasy.Middleware;
using FakeXrmEasy.Middleware.Crud;
using FakeXrmEasy.Middleware.Messages;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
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
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;

[TestClass]
[DoNotParallelize]
public class BackupRefactorK7Tests
{
    private string _origCwd = null!;
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _origCwd = Environment.CurrentDirectory;
        _tempDir = Path.Combine(Path.GetTempPath(), $"dk_k7_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        Environment.CurrentDirectory = _tempDir;
    }

    [TestCleanup]
    public void Cleanup()
    {
        Environment.CurrentDirectory = _origCwd;
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private static IXrmFakedContext CreateContext() => MiddlewareBuilder.New()
        .AddCrud()
        .AddFakeMessageExecutors()
        .UseCrud()
        .UseMessages()
        .SetLicense(FakeXrmEasy.Abstractions.Enums.FakeXrmEasyLicense.RPL_1_5)
        .Build();

    private static void SetProp(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    private static EntityMetadata MakeAccountMeta()
    {
        var name = new StringAttributeMetadata { LogicalName = "name", SchemaName = "Name", DisplayName = new Label("Account Name", 1033), Format = StringFormat.Text };
        var accountNumber = new StringAttributeMetadata { LogicalName = "accountnumber", SchemaName = "AccountNumber", DisplayName = new Label("Account Number", 1033), Format = StringFormat.Text };
        var accountId = new AttributeMetadata { LogicalName = "accountid", SchemaName = "AccountId", DisplayName = new Label("Account", 1033) };
        SetProp(accountId, "AttributeType", AttributeTypeCode.Uniqueidentifier);
        var meta = new EntityMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "account",
            SchemaName = "Account",
            DisplayName = new Label("Account", 1033)
        };
        SetProp(meta, "PrimaryIdAttribute", "accountid");
        SetProp(meta, "PrimaryNameAttribute", "name");
        SetProp(meta, "ObjectTypeCode", 1);
        SetProp(meta, "Attributes", new AttributeMetadata[] { name, accountNumber, accountId });
        return meta;
    }

    private static string ValidFormXml(string label = "General") =>
        $"<form><tabs><tab name='tab_general' id='{{11111111-1111-1111-1111-111111111111}}'><labels><label description='{label}' languagecode='1033'/></labels><columns><column width='100%'><sections><section name='sec1' id='{{22222222-2222-2222-2222-222222222222}}'><labels><label description='Section' languagecode='1033'/></labels><rows><row><cell id='{{33333333-3333-3333-3333-333333333333}}'><labels><label description='Name' languagecode='1033'/></labels><control id='name' classid='{{4273EDBD-AC1D-40d3-9FB2-095C621B552D}}' datafieldname='name'/></cell></row></rows></section></sections></column></columns></tab></tabs></form>";

    // ──────────────────────────────────────────────
    // 1. Form: undo mismatched ID check + pre-undo backup + relative path
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Form_Undo_BlocksMismatchedFormId_And_SavesPreUndoBackup()
    {
        var ctx = CreateContext();
        var formA = Guid.NewGuid();
        var formB = Guid.NewGuid();
        ctx.Initialize(new[]
        {
            new Entity("systemform", formA)
            {
                ["formid"] = formA,
                ["name"] = "Form A",
                ["objecttypecode"] = "account",
                ["type"] = new OptionSetValue(2),
                ["formxml"] = ValidFormXml("Current A")
            },
            new Entity("systemform", formB)
            {
                ["formid"] = formB,
                ["name"] = "Form B",
                ["objecttypecode"] = "account",
                ["type"] = new OptionSetValue(2),
                ["formxml"] = ValidFormXml("Current B")
            }
        });

        var svc = new K7OrgService(ctx.GetOrganizationService(), MakeAccountMeta());
        var tool = new ManageFormTool(svc, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            _envFolder = "mcp-dev"
        };

        // Update Form A -> writes backup under .devkit/mcp-dev/form/account/
        var upd = await tool.manage_form(null!, "update", "account", form_id: formA.ToString(), formxml: ValidFormXml("Updated A"));
        Assert.IsFalse(upd.IsError == true, upd.GetText());
        var updJson = upd.StructuredContent!.Value;
        var backupPath = updJson.GetProperty("backupPath").GetString()!;
        StringAssert.Contains(backupPath, Path.Combine(".devkit", "mcp-dev", "form", "account"));
        StringAssert.Contains(Path.GetFileName(backupPath), $"{formA:N}-");
        StringAssert.Contains(Path.GetFileName(backupPath), "-update.formxml.json");

        // Undo Form B using Form A's backup -> blocked
        var mismatch = await tool.manage_form(null!, "undo", "account", form_id: formB.ToString(), backup_path: backupPath);
        Assert.IsTrue(mismatch.IsError == true);
        StringAssert.Contains(mismatch.GetText(), "belongs to form");

        // Undo Form A using relative path -> succeeds and saves pre_undo backup
        var relativeBackup = Path.GetRelativePath(_tempDir, backupPath);
        var undo = await tool.manage_form(null!, "undo", "account", form_id: formA.ToString(), backup_path: relativeBackup);
        Assert.IsFalse(undo.IsError == true, undo.GetText());
        var undoJson = undo.StructuredContent!.Value;
        var preUndoPath = undoJson.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(preUndoPath));
        StringAssert.Contains(Path.GetFileName(preUndoPath), "-pre_undo.formxml.json");

        // Update Form A using relative .formxml.json path resolved against _workspaceFolder (even when cwd differs)
        var otherCwd = Path.Combine(Path.GetTempPath(), $"dk_other_cwd_{Guid.NewGuid():N}");
        Directory.CreateDirectory(otherCwd);
        var prevCwd = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = otherCwd;
            typeof(ManageFormTool)
                .GetField("_workspaceFolder", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(tool, _tempDir);
            var resolvedContent = (string?)typeof(ManageFormTool)
                .GetMethod("ResolveFormXmlInputForWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(tool, [relativeBackup, false]);
            Assert.IsNotNull(resolvedContent);
            StringAssert.Contains(resolvedContent, "Current A");
        }
        finally
        {
            Environment.CurrentDirectory = prevCwd;
            try { Directory.Delete(otherCwd, recursive: true); } catch { }
        }
        var updateFromRelative = await tool.manage_form(null!, "update", "account", form_id: formA.ToString(), formxml: relativeBackup);
        Assert.IsFalse(updateFromRelative.IsError == true, updateFromRelative.GetText());
    }

    // ──────────────────────────────────────────────
    // 2. View: undo mismatched ID check + deleted view restore with original GUID
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task View_Undo_BlocksMismatchedViewId_And_RestoresDeletedViewWithOriginalGuid()
    {
        var ctx = CreateContext();
        var viewA = Guid.NewGuid();
        var viewB = Guid.NewGuid();
        const string fetch = "<fetch><entity name='account'><attribute name='name'/></entity></fetch>";
        const string layout = "<grid name='resultset' object='1' jump='name' select='1' icon='1' preview='1'><row name='result' id='accountid'><cell name='name' width='300'/></row></grid>";

        ctx.Initialize(new[]
        {
            new Entity("savedquery", viewA)
            {
                ["savedqueryid"] = viewA,
                ["name"] = "View A",
                ["returnedtypecode"] = "account",
                ["querytype"] = 0,
                ["ismanaged"] = false,
                ["isdefault"] = false,
                ["canbedeleted"] = new BooleanManagedProperty(true),
                ["fetchxml"] = fetch,
                ["layoutxml"] = layout
            },
            new Entity("savedquery", viewB)
            {
                ["savedqueryid"] = viewB,
                ["name"] = "View B",
                ["returnedtypecode"] = "account",
                ["querytype"] = 0,
                ["fetchxml"] = fetch,
                ["layoutxml"] = layout
            }
        });

        var svc = new K7OrgService(ctx.GetOrganizationService(), MakeAccountMeta());
        var tool = new ManageViewTool(svc, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true), new K7FakeWebApiExecutor())
        {
            _envFolder = "mcp-dev"
        };

        var upd = await tool.manage_view(null!, "update", "account", view_id: viewA.ToString(),
            fetchxml: "<fetch><entity name='account'><attribute name='name'/><attribute name='accountnumber'/></entity></fetch>");
        Assert.IsFalse(upd.IsError == true, upd.GetText());
        var fetchBak = upd.StructuredContent!.Value.GetProperty("fetchXmlBackupPath").GetString()!;
        var layoutBak = upd.StructuredContent!.Value.GetProperty("layoutXmlBackupPath").GetString()!;
        StringAssert.Contains(fetchBak, Path.Combine(".devkit", "mcp-dev", "view", "account"));

        // Mismatched view_id blocked
        var mismatch = await tool.manage_view(null!, "undo", "account", view_id: viewB.ToString(),
            backup_path: fetchBak, backup_path2: layoutBak);
        Assert.IsTrue(mismatch.IsError == true);
        StringAssert.Contains(mismatch.GetText(), "belongs to view");

        // Delete View A -> saves .view.json -> restore via undo re-creates with original GUID
        var del = await tool.manage_view(null!, "delete", "account", view_id: viewA.ToString());
        Assert.IsFalse(del.IsError == true, del.GetText());
        var deleteBak = del.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        StringAssert.EndsWith(deleteBak, "-delete.view.json");

        var restoreDel = await tool.manage_view(null!, "undo", "account", view_id: viewA.ToString(), backup_path: deleteBak);
        Assert.IsFalse(restoreDel.IsError == true, restoreDel.GetText());
        Assert.AreEqual(viewA.ToString(), restoreDel.StructuredContent!.Value.GetProperty("viewId").GetString());
        var recreated = svc.Retrieve("savedquery", viewA, new ColumnSet("name"));
        Assert.AreEqual("View A", recreated.GetAttributeValue<string>("name"));
    }

    // ──────────────────────────────────────────────
    // 3. Chart: rename backup + undo pre-undo backup + deleted chart re-create
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Chart_Rename_CreatesBackup_And_Undo_SavesPreUndoAndRecreatesDeleted()
    {
        var ctx = CreateContext();
        var chartId = Guid.NewGuid();
        ctx.Initialize(new Entity("savedqueryvisualization", chartId)
        {
            ["savedqueryvisualizationid"] = chartId,
            ["name"] = "Original Chart",
            ["primaryentitytypecode"] = "account",
            ["datadescription"] = "<datadefinition><fetchcollection><fetch mapping='logical' aggregate='true'><entity name='account'><attribute name='statecode' groupby='true' alias='grp'/><attribute name='name' aggregate='count' alias='cnt'/></entity></fetch></fetchcollection></datadefinition>",
            ["presentationdescription"] = "<Chart><Series><Series ChartType='Column' Name='cnt'/></Series></Chart>",
            ["description"] = "Original desc",
            ["ismanaged"] = false,
            ["isdefault"] = false,
            ["canbedeleted"] = new BooleanManagedProperty(true)
        });

        var svc = new K7OrgService(ctx.GetOrganizationService(), MakeAccountMeta());
        var tool = new ManageChartTool(svc, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true))
        {
            _envFolder = "mcp-dev"
        };

        var ren = await tool.manage_chart(null!, "rename", "account", chart_id: chartId.ToString(), chart_name: "Renamed Chart");
        Assert.IsFalse(ren.IsError == true, ren.GetText());
        var renameBackup = ren.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        StringAssert.Contains(renameBackup, Path.Combine(".devkit", "mcp-dev", "chart", "account"));
        StringAssert.Contains(Path.GetFileName(renameBackup), "-rename.chart.json");

        // Undo existing chart -> restores name and saves pre_undo backup
        var undoExisting = await tool.manage_chart(null!, "undo", "account", chart_id: chartId.ToString(), backup_path: renameBackup);
        Assert.IsFalse(undoExisting.IsError == true, undoExisting.GetText());
        var preUndo = undoExisting.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        StringAssert.Contains(Path.GetFileName(preUndo), "-pre_undo.chart.json");
        Assert.AreEqual("Original Chart", svc.Retrieve("savedqueryvisualization", chartId, new ColumnSet("name")).GetAttributeValue<string>("name"));

        // Delete chart -> undo re-creates with original GUID
        var del = await tool.manage_chart(null!, "delete", "account", chart_id: chartId.ToString());
        Assert.IsFalse(del.IsError == true, del.GetText());
        var delBackup = del.StructuredContent!.Value.GetProperty("backupPath").GetString()!;

        var undoDeleted = await tool.manage_chart(null!, "undo", "account", chart_id: chartId.ToString(), backup_path: delBackup);
        Assert.IsFalse(undoDeleted.IsError == true, undoDeleted.GetText());
        Assert.AreEqual(chartId.ToString(), undoDeleted.StructuredContent!.Value.GetProperty("chartId").GetString());
        Assert.AreEqual("Original Chart", svc.Retrieve("savedqueryvisualization", chartId, new ColumnSet("name")).GetAttributeValue<string>("name"));
    }

    // ──────────────────────────────────────────────
    // 4. App: uniquename folder scope + undo restores name/description/icon
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task App_UpdateUsesUniqueNameScope_And_UndoRestoresAppMetadata()
    {
        var ctx = CreateContext();
        var appId = Guid.NewGuid();
        var appUniqueId = Guid.NewGuid();
        var siteMapId = Guid.NewGuid();
        var icon1 = Guid.NewGuid();
        var icon2 = Guid.NewGuid();
        const string siteMapXml = "<SiteMap><Area Id='area_default' Title='Sales'><Group Id='group_default' Title='My Work'><SubArea Id='sa_account' Entity='account'/></Group></Area></SiteMap>";

        ctx.Initialize(new[]
        {
            new Entity("appmodule", appId)
            {
                ["appmoduleid"] = appId,
                ["appmoduleidunique"] = appUniqueId,
                ["name"] = "Display Name One",
                ["uniquename"] = "devkit_sales_app",
                ["description"] = "Old Desc",
                ["webresourceid"] = icon1
            },
            new Entity("sitemap", siteMapId)
            {
                ["sitemapid"] = siteMapId,
                ["sitemapnameunique"] = "devkit_sales_app",
                ["sitemapxml"] = siteMapXml
            },
            new Entity("appmodulecomponent", Guid.NewGuid())
            {
                ["appmoduleidunique"] = new EntityReference("appmodule", appUniqueId),
                ["componenttype"] = new OptionSetValue(62),
                ["objectid"] = siteMapId
            },
            new Entity("webresource", icon2)
            {
                ["webresourceid"] = icon2,
                ["name"] = "new_icon.svg",
                ["webresourcetype"] = new OptionSetValue(11)
            }
        });

        var svc = new K7OrgService(ctx.GetOrganizationService(), MakeAccountMeta());
        var tool = new ManageAppTool(svc, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            _envFolder = "mcp-dev"
        };

        var upd = await tool.manage_app(null!, "update", app: "devkit_sales_app",
            display_name: "Display Name Two", description: "New Desc", icon_webresource: "new_icon.svg");
        Assert.IsFalse(upd.IsError == true, upd.GetText());
        var backupPath = upd.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        StringAssert.Contains(backupPath, Path.Combine(".devkit", "mcp-dev", "app", "devkit_sales_app"));
        StringAssert.Contains(Path.GetFileName(backupPath), $"{appId:N}-");
        StringAssert.Contains(Path.GetFileName(backupPath), "-update.app.json");

        var undo = await tool.manage_app(null!, "undo", app: "devkit_sales_app", backup_path: backupPath);
        Assert.IsFalse(undo.IsError == true, undo.GetText());
        var preUndoPath = undo.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        StringAssert.Contains(Path.GetFileName(preUndoPath), "-pre_undo.app.json");

        var restored = svc.Retrieve("appmodule", appId, new ColumnSet("name", "description", "webresourceid"));
        Assert.AreEqual("Display Name One", restored.GetAttributeValue<string>("name"));
        Assert.AreEqual("Old Desc", restored.GetAttributeValue<string>("description"));
        Assert.AreEqual(icon1, restored.GetAttributeValue<Guid>("webresourceid"));
    }

    // ──────────────────────────────────────────────
    // 5. Role: delete records assignedUsers/assignedTeams + restore reuses original GUID
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Role_Delete_RecordsAssignments_And_RestoreReusesOriginalGuid()
    {
        var ctx = CreateContext();
        var roleId = Guid.NewGuid();
        var buId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var privId = Guid.NewGuid();

        ctx.Initialize(new[]
        {
            new Entity("role", roleId)
            {
                ["roleid"] = roleId,
                ["name"] = "Custom Role",
                ["businessunitid"] = new EntityReference("businessunit", buId),
                ["ismanaged"] = false
            },
            new Entity("businessunit", buId) { ["businessunitid"] = buId, ["name"] = "Root BU" },
            new Entity("systemuser", userId) { ["systemuserid"] = userId, ["fullname"] = "Alice" },
            new Entity("team", teamId) { ["teamid"] = teamId, ["name"] = "Sales Team" },
            new Entity("systemuserroles", Guid.NewGuid()) { ["roleid"] = roleId, ["systemuserid"] = userId },
            new Entity("teamroles", Guid.NewGuid()) { ["roleid"] = roleId, ["teamid"] = teamId },
            new Entity("privilege", privId) { ["privilegeid"] = privId, ["name"] = "prvReadaccount" },
            new Entity("roleprivileges", Guid.NewGuid()) { ["roleid"] = roleId, ["privilegeid"] = privId, ["privilegedepthmask"] = 8 }
        });

        var svc = new K7OrgService(ctx.GetOrganizationService(), MakeAccountMeta());
        var tool = new ManageRoleTool(svc, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true))
        {
            _envFolder = "mcp-dev"
        };

        var del = await tool.manage_role(null!, "delete", role_id: roleId.ToString());
        Assert.IsFalse(del.IsError == true, del.GetText());
        var backupPath = del.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        StringAssert.Contains(backupPath, Path.Combine(".devkit", "mcp-dev", "role", roleId.ToString("N")));
        StringAssert.Contains(Path.GetFileName(backupPath), "-delete.role.json");

        var backupJson = File.ReadAllText(backupPath);
        StringAssert.Contains(backupJson, userId.ToString());
        StringAssert.Contains(backupJson, "Alice");
        StringAssert.Contains(backupJson, teamId.ToString());
        StringAssert.Contains(backupJson, "Sales Team");

        var restore = await tool.manage_role(null!, "undo", backup_path: backupPath);
        Assert.IsFalse(restore.IsError == true, restore.GetText());
        Assert.AreEqual(roleId.ToString(), restore.StructuredContent!.Value.GetProperty("roleId").GetString());
        StringAssert.Contains(restore.GetText(), "original role ID preserved");
    }

    // ──────────────────────────────────────────────
    // 6. Ribbon: undo blocks mismatched entity & saves pre-undo backup
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Ribbon_Undo_BlocksMismatchedEntity_And_SavesPreUndoBackup()
    {
        var ctx = CreateContext();
        var solutionId = Guid.NewGuid();
        ctx.Initialize(new Entity("solution", solutionId) { ["solutionid"] = solutionId, ["uniquename"] = "devkit_ribbon" });
        var svc = new K7OrgService(ctx.GetOrganizationService(), MakeAccountMeta());
        var tool = new ManageRibbonTool(svc, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            _envFolder = "mcp-dev"
        };

        var dir = DevKitWorkspaceHelper.GetResourceDirectory(_tempDir, "mcp-dev", "ribbon", "account");
        var backupId = Guid.NewGuid();
        var backupJson = TestBackupEnvelopeHelper.Wrap("ribbon", new
        {
            backupId = backupId.ToString(),
            entity = "account",
            timestamp = "2026-11-29T10:00:00",
            timestampUtc = DateTime.UtcNow.ToString("O"),
            ribbonDiffXml = "<RibbonDiffXml><CustomActions/><Templates><RibbonTemplates Id='Mscrm.Templates'/></Templates><CommandDefinitions/><RuleDefinitions><TabDisplayRules/><DisplayRules/><EnableRules/></RuleDefinitions><LocLabels/></RibbonDiffXml>"
        }, tool: "manage_commanding");
        var backupPath = DevKitWorkspaceHelper.WriteUniqueBackupText(dir, backupId, "update.ribbon.json", backupJson);

        var mismatch = await tool.manage_ribbon(null!, "undo", "contact", backup_path: backupPath);
        Assert.IsTrue(mismatch.IsError == true);
        StringAssert.Contains(mismatch.GetText(), "belongs to entity 'account'");

        var relPath = Path.GetRelativePath(_tempDir, backupPath);
        var undo = await tool.manage_ribbon(null!, "undo", "account", backup_path: relPath);
        Assert.IsFalse(undo.IsError == true, undo.GetText());
        var preUndo = undo.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(preUndo));
        StringAssert.Contains(preUndo, Path.Combine(".devkit", "mcp-dev", "ribbon", "account"));
        StringAssert.Contains(Path.GetFileName(preUndo), "-pre_undo.ribbon.json");
    }

    // ──────────────────────────────────────────────
    // 7. Report: server update saves .report.json backup
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Report_ServerUpdate_SavesJsonBackupBeforeUpdate()
    {
        var reportId = Guid.NewGuid();
        var ctx = CreateContext();
        ctx.Initialize(new Entity("report", reportId)
        {
            ["reportid"] = reportId,
            ["name"] = "Sales Summary",
            ["filename"] = "SalesSummary.rdl",
            ["languagecode"] = 1033,
            ["ismanaged"] = false,
            ["iscustomizable"] = new BooleanManagedProperty(true),
            ["description"] = "Old report desc",
            ["defaultfilter"] = "<ReportFilter/>",
            ["bodytext"] = "<Report>old</Report>"
        });
        var svc = new K7FakeAsyncService(new K7OrgService(ctx.GetOrganizationService(), MakeAccountMeta()));
        var tool = new ManageReportTool(svc, new McpDryRunOptions(), new McpExecutionContext(false), null)
        {
            _envFolder = "mcp-dev"
        };

        var upd = await tool.manage_report(null!, "update", report_id: reportId.ToString(), description: "New report desc");
        Assert.IsFalse(upd.IsError == true, upd.GetText());
        var backupPath = upd.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));
        StringAssert.Contains(backupPath, Path.Combine(".devkit", "mcp-dev", "report"));
        StringAssert.Contains(Path.GetFileName(backupPath), $"{reportId:N}-");
        StringAssert.Contains(Path.GetFileName(backupPath), "-update.report.json");

        var content = File.ReadAllText(backupPath);
        StringAssert.Contains(content, "Old report desc");
        StringAssert.Contains(content, "<Report>old</Report>");
    }

    private sealed class K7OrgService(IOrganizationService inner, EntityMetadata accountMeta) : IOrganizationService
    {
        public Guid Create(Entity entity) => inner.Create(entity);
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => inner.Retrieve(entityName, id, columnSet);
        public void Update(Entity entity) => inner.Update(entity);
        public void Delete(string entityName, Guid id) => inner.Delete(entityName, id);
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            inner.Associate(entityName, entityId, relationship, relatedEntities);
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            inner.Disassociate(entityName, entityId, relationship, relatedEntities);

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is FetchExpression fetch && fetch.Query.Contains("name='role'"))
            {
                return new EntityCollection(new List<Entity>
                {
                    new("role", Guid.NewGuid()) { ["name"] = DynamicsCrm.DevKit.Shared.Const.SystemAdministratorRoleName }
                });
            }
            return inner.RetrieveMultiple(query);
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (Infrastructure.DraftFixture.TryRead(this, request) is { } draft) return draft;
            if (request is WhoAmIRequest)
            {
                var r = new WhoAmIResponse();
                r.Results["UserId"] = Guid.NewGuid();
                return r;
            }
            if (request is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { accountMeta, new EntityMetadata { MetadataId = Guid.NewGuid(), LogicalName = "contact", SchemaName = "Contact" } };
                return r;
            }
            if (request is RetrieveEntityRequest re)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = string.Equals(re.LogicalName, "account", StringComparison.OrdinalIgnoreCase)
                    ? accountMeta
                    : new EntityMetadata { MetadataId = Guid.NewGuid(), LogicalName = re.LogicalName, SchemaName = re.LogicalName };
                return r;
            }
            if (request is PublishAllXmlAsyncRequest)
            {
                var r = new PublishAllXmlAsyncResponse();
                r.Results["AsyncOperationId"] = Guid.NewGuid();
                return r;
            }
            if (request is ImportSolutionRequest)
            {
                return new ImportSolutionResponse();
            }
            if (request is ExportSolutionRequest)
            {
                using var ms = new MemoryStream();
                using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    var entry = zip.CreateEntry("customizations.xml");
                    using var sw = new StreamWriter(entry.Open());
                    sw.Write("<ImportExportXml><Entities><Entity><Name>account</Name><RibbonDiffXml><CustomActions/><Templates><RibbonTemplates Id='Mscrm.Templates'/></Templates><CommandDefinitions/><RuleDefinitions><TabDisplayRules/><DisplayRules/><EnableRules/></RuleDefinitions><LocLabels/></RibbonDiffXml></Entity></Entities></ImportExportXml>");
                }
                var r = new ExportSolutionResponse();
                r.Results["ExportSolutionFile"] = ms.ToArray();
                return r;
            }
            if (request is PublishXmlRequest or PublishAllXmlRequest or ValidateAppRequest or RetrieveDependenciesForDeleteRequest)
            {
                if (request is RetrieveDependenciesForDeleteRequest)
                    return new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                return new OrganizationResponse();
            }
            if (request is RetrieveEntityRibbonRequest)
            {
                using var ms = new MemoryStream();
                using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    var entry = zip.CreateEntry("RibbonXml.xml");
                    using var sw = new StreamWriter(entry.Open());
                    sw.Write("<RibbonDiffXml><CustomActions/><Templates><RibbonTemplates Id='Mscrm.Templates'/></Templates><CommandDefinitions/><RuleDefinitions><TabDisplayRules/><DisplayRules/><EnableRules/></RuleDefinitions><LocLabels/></RibbonDiffXml>");
                }
                var r = new RetrieveEntityRibbonResponse();
                r.Results["CompressedEntityXml"] = ms.ToArray();
                return r;
            }
            if (request is ReplacePrivilegesRoleRequest or AddPrivilegesRoleRequest)
                return new OrganizationResponse();

            return inner.Execute(request);
        }
    }

    private sealed class K7FakeAsyncService(IOrganizationService inner) : IOrganizationServiceAsync2
    {
        public Guid Create(Entity entity) => inner.Create(entity);
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => inner.Retrieve(entityName, id, columnSet);
        public void Update(Entity entity) => inner.Update(entity);
        public void Delete(string entityName, Guid id) => inner.Delete(entityName, id);
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => inner.Associate(entityName, entityId, relationship, relatedEntities);
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => inner.Disassociate(entityName, entityId, relationship, relatedEntities);
        public EntityCollection RetrieveMultiple(QueryBase query) => inner.RetrieveMultiple(query);
        public OrganizationResponse Execute(OrganizationRequest request) => inner.Execute(request);
        public Task<Guid> CreateAsync(Entity entity) => Task.FromResult(Create(entity));
        public Task<Guid> CreateAsync(Entity entity, CancellationToken cancellationToken) => Task.FromResult(Create(entity));
        public Task<Entity> CreateAndReturnAsync(Entity entity, CancellationToken cancellationToken)
        {
            entity.Id = Create(entity);
            return Task.FromResult(entity);
        }
        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet) => Task.FromResult(Retrieve(entityName, id, columnSet));
        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet, CancellationToken cancellationToken) => Task.FromResult(Retrieve(entityName, id, columnSet));
        public Task UpdateAsync(Entity entity) { Update(entity); return Task.CompletedTask; }
        public Task UpdateAsync(Entity entity, CancellationToken cancellationToken) { Update(entity); return Task.CompletedTask; }
        public Task DeleteAsync(string entityName, Guid id) { Delete(entityName, id); return Task.CompletedTask; }
        public Task DeleteAsync(string entityName, Guid id, CancellationToken cancellationToken) { Delete(entityName, id); return Task.CompletedTask; }
        public Task AssociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { Associate(entityName, entityId, relationship, relatedEntities); return Task.CompletedTask; }
        public Task AssociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities, CancellationToken cancellationToken) { Associate(entityName, entityId, relationship, relatedEntities); return Task.CompletedTask; }
        public Task DisassociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { Disassociate(entityName, entityId, relationship, relatedEntities); return Task.CompletedTask; }
        public Task DisassociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities, CancellationToken cancellationToken) { Disassociate(entityName, entityId, relationship, relatedEntities); return Task.CompletedTask; }
        public Task<EntityCollection> RetrieveMultipleAsync(QueryBase query) => Task.FromResult(RetrieveMultiple(query));
        public Task<EntityCollection> RetrieveMultipleAsync(QueryBase query, CancellationToken cancellationToken) => Task.FromResult(RetrieveMultiple(query));
        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request) => Task.FromResult(Execute(request));
        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request, CancellationToken cancellationToken) => Task.FromResult(Execute(request));
    }

    private sealed class K7FakeWebApiExecutor : IWebApiExecutor
    {
        public string CurrentAccessToken => string.Empty;

        public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string? body, Dictionary<string, List<string>>? customHeaders, string? contentType = null, CancellationToken cancellationToken = default) =>
            new(HttpStatusCode.OK);

        public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string? body, Dictionary<string, List<string>>? customHeaders, string? contentType = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));
    }
}
