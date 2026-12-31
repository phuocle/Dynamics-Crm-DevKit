using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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
using System.ServiceModel;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageChart;

[TestClass]
[DoNotParallelize]
public sealed class ManageChartToolTests_Step6A
{
    private IDisposable _cwdScope = null!;
    private string _tempDir = null!;
    private InMemoryChartOrgService _org = null!;

    private static readonly Guid User1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid User2 = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private const string SingleMeasureAccountXml =
        "<datadefinition><fetchcollection><fetch mapping=\"logical\" aggregate=\"true\"><entity name=\"account\">" +
        "<attribute alias=\"agg_count\" name=\"importsequencenumber\" aggregate=\"count\" />" +
        "<attribute groupby=\"true\" alias=\"grp_state\" name=\"statecode\" />" +
        "</entity></fetch></fetchcollection><categorycollection><category><measurecollection>" +
        "<measure alias=\"agg_count\" /></measurecollection></category></categorycollection></datadefinition>";

    private const string MultiMeasureAccountXml =
        "<datadefinition><fetchcollection><fetch mapping=\"logical\" aggregate=\"true\"><entity name=\"account\">" +
        "<attribute alias=\"sum_rev\" name=\"revenue\" aggregate=\"sum\" />" +
        "<attribute alias=\"cnt_seq\" name=\"importsequencenumber\" aggregate=\"count\" />" +
        "<attribute groupby=\"true\" alias=\"grp_state\" name=\"statecode\" />" +
        "</entity></fetch></fetchcollection><categorycollection><category>" +
        "<measurecollection><measure alias=\"sum_rev\" /></measurecollection>" +
        "<measurecollection><measure alias=\"cnt_seq\" /></measurecollection>" +
        "</category></categorycollection></datadefinition>";

    private const string UpdatedMultiMeasureAccountXml =
        "<datadescription><fetchcollection><fetch mapping=\"logical\" aggregate=\"true\"><entity name=\"account\">" +
        "<attribute alias=\"avg_rev\" name=\"revenue\" aggregate=\"avg\" />" +
        "<attribute alias=\"max_seq\" name=\"importsequencenumber\" aggregate=\"max\" />" +
        "<attribute groupby=\"true\" alias=\"grp_ind\" name=\"industrycode\" />" +
        "<filter type=\"and\"><condition attribute=\"statecode\" operator=\"eq\" value=\"0\" /></filter>" +
        "</entity></fetch></fetchcollection><categorycollection><category>" +
        "<measurecollection><measure alias=\"avg_rev\" /></measurecollection>" +
        "<measurecollection><measure alias=\"max_seq\" /></measurecollection>" +
        "</category></categorycollection></datadescription>";

    private const string ColumnPresentationXml =
        "<Chart><Series><Series ChartType=\"Column\" Name=\"agg_count\" /></Series></Chart>";

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-chart-step6a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _cwdScope = WorkspaceFolderHelper.OverrideCurrentDirectory(_tempDir);
        _org = new InMemoryChartOrgService();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _cwdScope?.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private ManageChartTool NewTool(bool dryRun = false, bool bypassElicitation = true) =>
        new(_org, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(false, bypassElicitation: bypassElicitation));

    private static string GetText(CallToolResult result) =>
        ((TextContentBlock)result.Content[0]).Text;

    private static JsonElement GetStructured(CallToolResult result)
    {
        Assert.IsNotNull(result.StructuredContent, "Expected structuredContent.");
        return result.StructuredContent!.Value;
    }

    // ── L288.1 / L564.1: Personal Charts (userqueryvisualization) ────────

    [TestMethod]
    public async Task PersonalChart_UpdateDataDescriptionXml_WithSameNameSystemChart_OnlyMutatesUserQueryVisualizationAndMatchesReadBack()
    {
        var sysChartId = _org.SeedSystemChart("C1", "account", SingleMeasureAccountXml, ColumnPresentationXml);
        var personalChartId = _org.SeedPersonalChart("C1", "account", User1, SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();

        var result = await NewTool().manage_chart(
            null!,
            action: "update",
            entity_name: "account",
            chart_name: "C1",
            scope: "personal",
            owner_id: User1.ToString(),
            datadescription: MultiMeasureAccountXml);

        Assert.IsFalse(result.IsError == true, GetText(result));
        var json = GetStructured(result);
        Assert.AreEqual("personal", json.GetProperty("scope").GetString());
        Assert.AreEqual(User1.ToString(), json.GetProperty("ownerId").GetString());
        Assert.AreEqual(personalChartId.ToString(), json.GetProperty("chartId").GetString());
        Assert.AreEqual(MultiMeasureAccountXml, json.GetProperty("dataDescription").GetString());

        // System chart with the same name C1 must NEVER be touched or queried.
        Assert.AreEqual(0, _org.ReadsFor("savedqueryvisualization"), "Personal chart update must not read savedqueryvisualization.");
        Assert.AreEqual(0, _org.WritesFor("savedqueryvisualization"), "Personal chart update must not write savedqueryvisualization.");
        Assert.AreEqual(SingleMeasureAccountXml, _org.GetSystemChart(sysChartId)!["datadescription"]);

        // Read-back via detail confirms userqueryvisualization matches the exact XML.
        var detail = await NewTool().manage_chart(
            null!,
            action: "detail",
            entity_name: "account",
            chart_id: personalChartId.ToString(),
            scope: "personal",
            owner_id: User1.ToString());

        Assert.IsFalse(detail.IsError == true, GetText(detail));
        Assert.AreEqual(MultiMeasureAccountXml, GetStructured(detail).GetProperty("dataDescription").GetString());
        Assert.AreEqual(0, _org.ReadsFor("savedqueryvisualization"));
    }

    [TestMethod]
    public async Task PersonalChart_FullCrud_ListDetailCreateUpdateRenameDeleteUndo_WorksOnUserQueryVisualization()
    {
        // Seed another user's personal chart and a system chart to ensure strict scoping.
        _org.SeedPersonalChart("Other User Chart", "account", User2, SingleMeasureAccountXml, ColumnPresentationXml);
        _org.SeedSystemChart("System Chart", "account", SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();

        var tool = NewTool();

        // 1. CREATE
        var created = await tool.manage_chart(
            null!,
            action: "create",
            entity_name: "account",
            chart_name: "My Personal Chart",
            chart_type: "Column",
            group_by_column: "statecode",
            aggregate_column: "revenue",
            aggregate_type: "sum",
            description: "initial personal desc",
            scope: "personal",
            owner_id: User1.ToString());

        Assert.IsFalse(created.IsError == true, GetText(created));
        var createdJson = GetStructured(created);
        Assert.AreEqual("created", createdJson.GetProperty("status").GetString());
        Assert.AreEqual("personal", createdJson.GetProperty("scope").GetString());
        Assert.AreEqual(User1.ToString(), createdJson.GetProperty("ownerId").GetString());
        Assert.IsFalse(createdJson.GetProperty("published").GetBoolean());
        var personalId = createdJson.GetProperty("chartId").GetString()!;

        // 2. LIST (filtered by owner_id = User1)
        var listed = await tool.manage_chart(
            null!,
            action: "list",
            entity_name: "account",
            scope: "personal",
            owner_id: User1.ToString());

        Assert.IsFalse(listed.IsError == true, GetText(listed));
        var listJson = GetStructured(listed);
        Assert.AreEqual("personal", listJson.GetProperty("scope").GetString());
        Assert.AreEqual(1, listJson.GetProperty("totalCount").GetInt32());
        Assert.AreEqual(personalId, listJson.GetProperty("charts")[0].GetProperty("chartId").GetString());

        // 3. DETAIL
        var detail = await tool.manage_chart(
            null!,
            action: "detail",
            chart_id: personalId,
            scope: "personal",
            owner_id: User1.ToString());

        Assert.IsFalse(detail.IsError == true, GetText(detail));
        Assert.AreEqual("My Personal Chart", GetStructured(detail).GetProperty("chartName").GetString());

        // 4. UPDATE
        var updated = await tool.manage_chart(
            null!,
            action: "update",
            chart_id: personalId,
            description: "updated personal desc",
            scope: "personal",
            owner_id: User1.ToString());

        Assert.IsFalse(updated.IsError == true, GetText(updated));
        var updateBackupPath = GetStructured(updated).GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(updateBackupPath));
        Assert.IsTrue(File.Exists(updateBackupPath));

        // 5. RENAME
        var renamed = await tool.manage_chart(
            null!,
            action: "rename",
            chart_id: personalId,
            chart_name: "Renamed Personal Chart",
            scope: "personal",
            owner_id: User1.ToString());

        Assert.IsFalse(renamed.IsError == true, GetText(renamed));
        Assert.AreEqual("Renamed Personal Chart", _org.GetPersonalChart(Guid.Parse(personalId))!["name"]);

        // 6. DELETE (creates Envelope v2 backup + removes from userqueryvisualization)
        var deleted = await tool.manage_chart(
            null!,
            action: "delete",
            chart_id: personalId,
            scope: "personal",
            owner_id: User1.ToString());

        Assert.IsFalse(deleted.IsError == true, GetText(deleted));
        var deleteJson = GetStructured(deleted);
        Assert.AreEqual("deleted", deleteJson.GetProperty("status").GetString());
        Assert.AreEqual("personal", deleteJson.GetProperty("scope").GetString());
        var deleteBackupPath = deleteJson.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(deleteBackupPath));
        Assert.IsNull(_org.GetPersonalChart(Guid.Parse(personalId)));

        // 7. UNDO (re-creates deleted personal chart on userqueryvisualization)
        var undone = await tool.manage_chart(
            null!,
            action: "undo",
            chart_id: personalId,
            backup_path: deleteBackupPath,
            scope: "personal",
            owner_id: User1.ToString());

        Assert.IsFalse(undone.IsError == true, GetText(undone));
        var undoJson = GetStructured(undone);
        Assert.AreEqual("restored", undoJson.GetProperty("status").GetString());
        Assert.AreEqual("personal", undoJson.GetProperty("scope").GetString());
        var restoredEntity = _org.GetPersonalChart(Guid.Parse(personalId));
        Assert.IsNotNull(restoredEntity);
        Assert.AreEqual("Renamed Personal Chart", restoredEntity!["name"]);
        Assert.AreEqual(User1, restoredEntity.GetAttributeValue<EntityReference>("ownerid").Id);

        // ZERO touches to savedqueryvisualization throughout the entire CRUD + undo lifecycle.
        Assert.AreEqual(0, _org.ReadsFor("savedqueryvisualization"));
        Assert.AreEqual(0, _org.WritesFor("savedqueryvisualization"));
    }

    [TestMethod]
    public async Task PersonalChart_MissingOrAccessDenied_NeverFallsBackToSavedQueryVisualization()
    {
        var sysId = _org.SeedSystemChart("OnlyInSystem", "account", SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();

        var tool = NewTool();

        // Missing by ID on userqueryvisualization -> must NOT fall back to savedqueryvisualization.
        var byId = await tool.manage_chart(null!, action: "detail", chart_id: sysId.ToString(), scope: "personal");
        Assert.IsTrue(byId.IsError == true);
        StringAssert.Contains(GetText(byId), "userqueryvisualization");
        Assert.AreEqual(0, _org.ReadsFor("savedqueryvisualization"));
        Assert.AreEqual(0, _org.TotalWrites);

        // Missing by name on userqueryvisualization -> must NOT fall back to savedqueryvisualization.
        var byName = await tool.manage_chart(null!, action: "detail", entity_name: "account", chart_name: "OnlyInSystem", scope: "personal");
        Assert.IsTrue(byName.IsError == true);
        StringAssert.Contains(GetText(byName), "userqueryvisualization");
        Assert.AreEqual(0, _org.ReadsFor("savedqueryvisualization"));
        Assert.AreEqual(0, _org.TotalWrites);

        // Access denied on userqueryvisualization -> must return error and NEVER fall back.
        _org.ThrowOnPersonalRead = () => new FaultException("SecLib::AccessCheckEx2 failed: prvReadUserQueryVisualization denied.");
        var deniedDetail = await tool.manage_chart(null!, action: "detail", chart_id: Guid.NewGuid().ToString(), scope: "personal");
        Assert.IsTrue(deniedDetail.IsError == true);
        Assert.AreEqual(0, _org.ReadsFor("savedqueryvisualization"));
        Assert.AreEqual(0, _org.TotalWrites);

        var deniedDelete = await tool.manage_chart(null!, action: "delete", chart_id: Guid.NewGuid().ToString(), scope: "personal");
        Assert.IsTrue(deniedDelete.IsError == true);
        Assert.AreEqual(0, _org.ReadsFor("savedqueryvisualization"));
        Assert.AreEqual(0, _org.TotalWrites);
    }

    [TestMethod]
    public async Task PersonalChart_WrongOwnerId_BlocksDetailUpdateRenameDelete_ZeroWrites()
    {
        var personalId = _org.SeedPersonalChart("U1 Chart", "account", User1, SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();

        var tool = NewTool();

        var detailErr = await tool.manage_chart(null!, action: "detail", chart_id: personalId.ToString(), scope: "personal", owner_id: User2.ToString());
        Assert.IsTrue(detailErr.IsError == true);
        StringAssert.Contains(GetText(detailErr), "owner_id");

        var updateErr = await tool.manage_chart(null!, action: "update", chart_id: personalId.ToString(), description: "hijack", scope: "personal", owner_id: User2.ToString());
        Assert.IsTrue(updateErr.IsError == true);
        StringAssert.Contains(GetText(updateErr), "owner_id");

        var renameErr = await tool.manage_chart(null!, action: "rename", chart_id: personalId.ToString(), chart_name: "Hijacked", scope: "personal", owner_id: User2.ToString());
        Assert.IsTrue(renameErr.IsError == true);
        StringAssert.Contains(GetText(renameErr), "owner_id");

        var deleteErr = await tool.manage_chart(null!, action: "delete", chart_id: personalId.ToString(), scope: "personal", owner_id: User2.ToString());
        Assert.IsTrue(deleteErr.IsError == true);
        StringAssert.Contains(GetText(deleteErr), "owner_id");

        Assert.AreEqual(0, _org.TotalWrites, "Owner mismatch must perform 0 writes.");
    }

    [TestMethod]
    public async Task PersonalChart_SetDefaultAndSolutionName_BlockedWithZeroWrites()
    {
        var personalId = _org.SeedPersonalChart("U1 Chart", "account", User1, SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();

        var tool = NewTool();

        var setDefaultErr = await tool.manage_chart(null!, action: "set_default", chart_id: personalId.ToString(), scope: "personal", owner_id: User1.ToString());
        Assert.IsTrue(setDefaultErr.IsError == true);
        StringAssert.Contains(GetText(setDefaultErr), "set_default");

        var solutionErr = await tool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "P1", chart_type: "Column", solution_name: "MySol", scope: "personal");
        Assert.IsTrue(solutionErr.IsError == true);
        StringAssert.Contains(GetText(solutionErr), "solution_name");

        Assert.AreEqual(0, _org.TotalWrites);
    }

    [TestMethod]
    public async Task PersonalChart_DryRun_CreateUpdateRenameDelete_ZeroWrites()
    {
        var personalId = _org.SeedPersonalChart("DryRun Personal", "account", User1, SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();

        var dryTool = NewTool(dryRun: true);

        var c = await dryTool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "New P", chart_type: "Column", scope: "personal", owner_id: User1.ToString());
        Assert.IsFalse(c.IsError == true, GetText(c));
        Assert.AreEqual("not_executed", GetStructured(c).GetProperty("status").GetString());

        var u = await dryTool.manage_chart(null!, action: "update", chart_id: personalId.ToString(), datadescription: MultiMeasureAccountXml, scope: "personal", owner_id: User1.ToString());
        Assert.IsFalse(u.IsError == true, GetText(u));
        Assert.AreEqual("not_executed", GetStructured(u).GetProperty("status").GetString());

        var r = await dryTool.manage_chart(null!, action: "rename", chart_id: personalId.ToString(), chart_name: "Renamed Dry", scope: "personal", owner_id: User1.ToString());
        Assert.IsFalse(r.IsError == true, GetText(r));
        Assert.AreEqual("not_executed", GetStructured(r).GetProperty("status").GetString());

        var d = await dryTool.manage_chart(null!, action: "delete", chart_id: personalId.ToString(), scope: "personal", owner_id: User1.ToString());
        Assert.IsFalse(d.IsError == true, GetText(d));
        Assert.AreEqual("not_executed", GetStructured(d).GetProperty("status").GetString());

        Assert.AreEqual(0, _org.TotalWrites, "DryRun must perform 0 writes.");
    }

    [TestMethod]
    public async Task PersonalChart_Delete_ConfirmationDeclined_ZeroWrites()
    {
        var personalId = _org.SeedPersonalChart("Confirm Personal", "account", User1, SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();

        var tool = NewTool(dryRun: false, bypassElicitation: false);
        tool.AskUser = (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

        var result = await tool.manage_chart(null!, action: "delete", chart_id: personalId.ToString(), scope: "personal", owner_id: User1.ToString());
        Assert.IsNotNull(_org.GetPersonalChart(personalId), "Declined delete must keep personal chart intact.");
        Assert.AreEqual(0, _org.TotalWrites);
    }

    [TestMethod]
    public async Task PersonalChart_Undo_CrossScopeMismatch_BlockedWithZeroWrites()
    {
        var personalId = _org.SeedPersonalChart("Personal For Undo", "account", User1, SingleMeasureAccountXml, ColumnPresentationXml);
        var updateRes = await NewTool().manage_chart(null!, action: "update", chart_id: personalId.ToString(), description: "v2", scope: "personal", owner_id: User1.ToString());
        var personalBackupPath = GetStructured(updateRes).GetProperty("backupPath").GetString()!;
        _org.ResetTracking();

        // Trying to undo a personal backup with default scope='system' must fail with 0 writes.
        var crossUndo = await NewTool().manage_chart(null!, action: "undo", chart_id: personalId.ToString(), backup_path: personalBackupPath, scope: "system");
        Assert.IsTrue(crossUndo.IsError == true);
        StringAssert.Contains(GetText(crossUndo), "scope='personal'");
        Assert.AreEqual(0, _org.TotalWrites);
    }

    // ── L288.2: Direct datadescription XML for create & update ───────────

    [TestMethod]
    public async Task DataDescriptionXml_MultiMeasure_CreateAndUpdate_RoundTrip_SystemAndPersonal()
    {
        var tool = NewTool();

        // System chart create with 2-measure raw datadescription XML (chart_type omitted -> auto-defaults to Column).
        var sysCreate = await tool.manage_chart(
            null!,
            action: "create",
            entity_name: "account",
            chart_name: "Multi Measure System",
            datadescription: MultiMeasureAccountXml,
            publish: false);

        Assert.IsFalse(sysCreate.IsError == true, GetText(sysCreate));
        var sysJson = GetStructured(sysCreate);
        Assert.AreEqual("created", sysJson.GetProperty("status").GetString());
        Assert.AreEqual("Column", sysJson.GetProperty("chartType").GetString());
        Assert.AreEqual(MultiMeasureAccountXml, sysJson.GetProperty("dataDescription").GetString());
        var sysId = Guid.Parse(sysJson.GetProperty("chartId").GetString()!);
        Assert.AreEqual(MultiMeasureAccountXml, _org.GetSystemChart(sysId)!["datadescription"]);

        // System chart update with updated 2-measure <datadescription> XML.
        var sysUpdate = await tool.manage_chart(
            null!,
            action: "update",
            chart_id: sysId.ToString(),
            datadescription: UpdatedMultiMeasureAccountXml,
            publish: false);

        Assert.IsFalse(sysUpdate.IsError == true, GetText(sysUpdate));
        Assert.AreEqual(UpdatedMultiMeasureAccountXml, GetStructured(sysUpdate).GetProperty("dataDescription").GetString());
        Assert.AreEqual(UpdatedMultiMeasureAccountXml, _org.GetSystemChart(sysId)!["datadescription"]);

        // Personal chart create + update with multi-measure raw datadescription XML.
        var persCreate = await tool.manage_chart(
            null!,
            action: "create",
            entity_name: "account",
            chart_name: "Multi Measure Personal",
            scope: "personal",
            owner_id: User1.ToString(),
            datadescription: MultiMeasureAccountXml);

        Assert.IsFalse(persCreate.IsError == true, GetText(persCreate));
        var persJson = GetStructured(persCreate);
        Assert.AreEqual("personal", persJson.GetProperty("scope").GetString());
        Assert.AreEqual(MultiMeasureAccountXml, persJson.GetProperty("dataDescription").GetString());
        var persId = Guid.Parse(persJson.GetProperty("chartId").GetString()!);
        Assert.AreEqual(MultiMeasureAccountXml, _org.GetPersonalChart(persId)!["datadescription"]);
    }

    [TestMethod]
    public async Task DataDescriptionXml_DryRun_CreateAndUpdate_ZeroWrites()
    {
        var sysId = _org.SeedSystemChart("DryRun DataXml", "account", SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();

        var dryTool = NewTool(dryRun: true);

        var c = await dryTool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "Dry Create", datadescription: MultiMeasureAccountXml);
        Assert.IsFalse(c.IsError == true, GetText(c));
        Assert.AreEqual("not_executed", GetStructured(c).GetProperty("status").GetString());
        Assert.AreEqual(MultiMeasureAccountXml, GetStructured(c).GetProperty("dataDescription").GetString());

        var u = await dryTool.manage_chart(null!, action: "update", chart_id: sysId.ToString(), datadescription: UpdatedMultiMeasureAccountXml);
        Assert.IsFalse(u.IsError == true, GetText(u));
        Assert.AreEqual("not_executed", GetStructured(u).GetProperty("status").GetString());
        Assert.AreEqual(UpdatedMultiMeasureAccountXml, GetStructured(u).GetProperty("dataDescription").GetString());

        Assert.AreEqual(0, _org.TotalWrites);
    }

    [TestMethod]
    public async Task DataDescriptionXml_MalformedDtdXxeAndStructureErrors_RejectedWithZeroWrites()
    {
        var sysId = _org.SeedSystemChart("Target Chart", "account", SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();
        var tool = NewTool();

        // 1. Malformed XML
        var malformed = await tool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "Bad1",
            chart_type: "Column", datadescription: "<datadefinition><fetchcollection><unclosed>");
        Assert.IsTrue(malformed.IsError == true);
        StringAssert.Contains(GetText(malformed), "syntax error");

        // 2. DTD / XXE attack payload
        const string xxeXml =
            "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]>" +
            "<datadefinition><fetchcollection><fetch aggregate=\"true\"><entity name=\"account\">" +
            "<attribute alias=\"a\" name=\"revenue\" aggregate=\"sum\" />" +
            "<attribute groupby=\"true\" alias=\"g\" name=\"statecode\" />" +
            "</entity></fetch></fetchcollection><categorycollection><category><measurecollection><measure alias=\"a\" /></measurecollection></category></categorycollection></datadefinition>";
        var xxeCreate = await tool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "Xxe",
            chart_type: "Column", datadescription: xxeXml);
        Assert.IsTrue(xxeCreate.IsError == true);
        StringAssert.Contains(GetText(xxeCreate), "DTD/XXE");

        var xxeUpdate = await tool.manage_chart(null!, action: "update", chart_id: sysId.ToString(), datadescription: xxeXml);
        Assert.IsTrue(xxeUpdate.IsError == true);
        StringAssert.Contains(GetText(xxeUpdate), "DTD/XXE");

        // 3. Entity mismatch (<entity name="contact"> on account chart)
        const string wrongEntityXml =
            "<datadefinition><fetchcollection><fetch aggregate=\"true\"><entity name=\"contact\">" +
            "<attribute alias=\"a\" name=\"importsequencenumber\" aggregate=\"count\" />" +
            "<attribute groupby=\"true\" alias=\"g\" name=\"statecode\" />" +
            "</entity></fetch></fetchcollection><categorycollection><category><measurecollection><measure alias=\"a\" /></measurecollection></category></categorycollection></datadefinition>";
        var wrongEntity = await tool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "WrongEnt",
            chart_type: "Column", datadescription: wrongEntityXml);
        Assert.IsTrue(wrongEntity.IsError == true);
        StringAssert.Contains(GetText(wrongEntity), "does not match target table");

        // 4. Missing <categorycollection>
        const string noCatXml =
            "<datadefinition><fetchcollection><fetch aggregate=\"true\"><entity name=\"account\">" +
            "<attribute alias=\"a\" name=\"revenue\" aggregate=\"sum\" />" +
            "<attribute groupby=\"true\" alias=\"g\" name=\"statecode\" />" +
            "</entity></fetch></fetchcollection></datadefinition>";
        var noCat = await tool.manage_chart(null!, action: "update", chart_id: sysId.ToString(), datadescription: noCatXml);
        Assert.IsTrue(noCat.IsError == true);
        StringAssert.Contains(GetText(noCat), "categorycollection");

        Assert.AreEqual(0, _org.TotalWrites, "Invalid XML/DTD/structure must perform 0 writes.");
    }

    [TestMethod]
    public async Task DataDescriptionXml_ConflictWithSpecParameters_RejectedWithZeroWrites()
    {
        var sysId = _org.SeedSystemChart("Conflict Chart", "account", SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();
        var tool = NewTool();

        var c1 = await tool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "C",
            datadescription: SingleMeasureAccountXml, group_by_column: "statecode");
        Assert.IsTrue(c1.IsError == true);
        StringAssert.Contains(GetText(c1), "group_by_column");

        var c2 = await tool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "C",
            datadescription: SingleMeasureAccountXml, measures: "revenue:sum");
        Assert.IsTrue(c2.IsError == true);
        StringAssert.Contains(GetText(c2), "measures");

        var c3 = await tool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "C",
            datadescription: SingleMeasureAccountXml, filter: "statecode=0");
        Assert.IsTrue(c3.IsError == true);
        StringAssert.Contains(GetText(c3), "filter");

        var u1 = await tool.manage_chart(null!, action: "update", chart_id: sysId.ToString(),
            datadescription: SingleMeasureAccountXml, aggregate_column: "revenue", aggregate_type: "sum");
        Assert.IsTrue(u1.IsError == true);
        StringAssert.Contains(GetText(u1), "aggregate_column");

        Assert.AreEqual(0, _org.TotalWrites, "Conflicting datadescription + spec params must perform 0 writes.");
    }

    [TestMethod]
    public async Task DataDescriptionXml_NonExistentColumnInMetadata_RejectedWithZeroWrites()
    {
        var sysId = _org.SeedSystemChart("Meta Chart", "account", SingleMeasureAccountXml, ColumnPresentationXml);
        _org.ResetTracking();
        var tool = NewTool();

        const string badColumnXml =
            "<datadefinition><fetchcollection><fetch aggregate=\"true\"><entity name=\"account\">" +
            "<attribute alias=\"a\" name=\"nonexistent_revenue_col\" aggregate=\"sum\" />" +
            "<attribute groupby=\"true\" alias=\"g\" name=\"statecode\" />" +
            "<filter type=\"and\"><condition attribute=\"bad_filter_col\" operator=\"eq\" value=\"1\" /></filter>" +
            "</entity></fetch></fetchcollection><categorycollection><category><measurecollection>" +
            "<measure alias=\"a\" /></measurecollection></category></categorycollection></datadefinition>";

        var createErr = await tool.manage_chart(null!, action: "create", entity_name: "account", chart_name: "BadCol",
            chart_type: "Column", datadescription: badColumnXml);
        Assert.IsTrue(createErr.IsError == true);
        StringAssert.Contains(GetText(createErr), "nonexistent_revenue_col");
        StringAssert.Contains(GetText(createErr), "bad_filter_col");

        var updateErr = await tool.manage_chart(null!, action: "update", chart_id: sysId.ToString(), datadescription: badColumnXml);
        Assert.IsTrue(updateErr.IsError == true);
        StringAssert.Contains(GetText(updateErr), "nonexistent_revenue_col");

        Assert.AreEqual(0, _org.TotalWrites, "Unknown columns in metadata check must perform 0 writes.");
    }

    [TestMethod]
    public async Task ScopeAndOwnerId_InvalidInputs_RejectedWithZeroWrites()
    {
        var tool = NewTool();

        var badScope = await tool.manage_chart(null!, action: "list", entity_name: "account", scope: "team");
        Assert.IsTrue(badScope.IsError == true);
        StringAssert.Contains(GetText(badScope), "Invalid scope");

        var badOwnerGuid = await tool.manage_chart(null!, action: "list", entity_name: "account", scope: "personal", owner_id: "not-a-guid");
        Assert.IsTrue(badOwnerGuid.IsError == true);
        StringAssert.Contains(GetText(badOwnerGuid), "not a valid owner_id GUID");

        var ownerOnSystem = await tool.manage_chart(null!, action: "list", entity_name: "account", scope: "system", owner_id: User1.ToString());
        Assert.IsTrue(ownerOnSystem.IsError == true);
        StringAssert.Contains(GetText(ownerOnSystem), "scope='personal'");

        Assert.AreEqual(0, _org.TotalWrites);
    }

    // ── In-memory fake IOrganizationService with strict table isolation ──

    private sealed class InMemoryChartOrgService : IOrganizationService
    {
        private readonly Dictionary<Guid, Entity> _systemCharts = new();
        private readonly Dictionary<Guid, Entity> _personalCharts = new();
        private readonly Dictionary<string, int> _reads = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _writes = new(StringComparer.OrdinalIgnoreCase);
        private readonly EntityMetadata _accountMeta;

        public Func<Exception>? ThrowOnPersonalRead { get; set; }

        public InMemoryChartOrgService()
        {
            _accountMeta = TestMetadata.Entity("account", "Account",
                TestMetadata.String("accountid", "Account"),
                TestMetadata.String("name", "Account Name"),
                TestMetadata.Picklist("statecode", "Status", (0, "Active"), (1, "Inactive")),
                TestMetadata.Picklist("industrycode", "Industry", (1, "Accounting"), (2, "Agriculture")),
                TestMetadata.Money("revenue", "Annual Revenue"),
                TestMetadata.Money("estimatedvalue", "Estimated Value"),
                TestMetadata.Integer("importsequencenumber", "Import Sequence Number"));
        }

        public int TotalWrites => _writes.Values.Sum();
        public int ReadsFor(string table) => _reads.TryGetValue(table, out var c) ? c : 0;
        public int WritesFor(string table) => _writes.TryGetValue(table, out var c) ? c : 0;

        public void ResetTracking()
        {
            _reads.Clear();
            _writes.Clear();
            ThrowOnPersonalRead = null;
        }

        public Guid SeedSystemChart(string name, string entity, string dataXml, string presXml)
        {
            var id = Guid.NewGuid();
            _systemCharts[id] = new Entity("savedqueryvisualization", id)
            {
                ["savedqueryvisualizationid"] = id,
                ["name"] = name,
                ["primaryentitytypecode"] = entity,
                ["datadescription"] = dataXml,
                ["presentationdescription"] = presXml,
                ["isdefault"] = false,
                ["ismanaged"] = false,
                ["canbedeleted"] = new BooleanManagedProperty(true),
                ["description"] = "system desc"
            };
            return id;
        }

        public Guid SeedPersonalChart(string name, string entity, Guid ownerId, string dataXml, string presXml)
        {
            var id = Guid.NewGuid();
            _personalCharts[id] = new Entity("userqueryvisualization", id)
            {
                ["userqueryvisualizationid"] = id,
                ["name"] = name,
                ["primaryentitytypecode"] = entity,
                ["datadescription"] = dataXml,
                ["presentationdescription"] = presXml,
                ["ownerid"] = new EntityReference("systemuser", ownerId),
                ["description"] = "personal desc"
            };
            return id;
        }

        public Entity? GetSystemChart(Guid id) => _systemCharts.TryGetValue(id, out var e) ? e : null;
        public Entity? GetPersonalChart(Guid id) => _personalCharts.TryGetValue(id, out var e) ? e : null;

        private void RecordRead(string table) => _reads[table] = ReadsFor(table) + 1;
        private void RecordWrite(string table) => _writes[table] = WritesFor(table) + 1;

        public Guid Create(Entity entity)
        {
            RecordWrite(entity.LogicalName);
            var id = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
            var clone = new Entity(entity.LogicalName, id);
            foreach (var kv in entity.Attributes) clone[kv.Key] = kv.Value;

            if (entity.LogicalName == "savedqueryvisualization")
            {
                clone["savedqueryvisualizationid"] = id;
                _systemCharts[id] = clone;
            }
            else if (entity.LogicalName == "userqueryvisualization")
            {
                clone["userqueryvisualizationid"] = id;
                _personalCharts[id] = clone;
            }
            return id;
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            RecordRead(entityName);
            if (entityName == "userqueryvisualization" && ThrowOnPersonalRead != null)
                throw ThrowOnPersonalRead();

            var store = entityName == "userqueryvisualization" ? _personalCharts : _systemCharts;
            return store.TryGetValue(id, out var e) ? CloneEntity(e) : null!;
        }

        public void Update(Entity entity)
        {
            RecordWrite(entity.LogicalName);
            var store = entity.LogicalName == "userqueryvisualization" ? _personalCharts : _systemCharts;
            if (!store.TryGetValue(entity.Id, out var existing))
                throw new FaultException($"{entity.LogicalName} '{entity.Id}' not found.");
            foreach (var kv in entity.Attributes)
                existing[kv.Key] = kv.Value;
        }

        public void Delete(string entityName, Guid id)
        {
            RecordWrite(entityName);
            var store = entityName == "userqueryvisualization" ? _personalCharts : _systemCharts;
            store.Remove(id);
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is not QueryExpression qe)
                return new EntityCollection();

            RecordRead(qe.EntityName);
            if (qe.EntityName == "userqueryvisualization" && ThrowOnPersonalRead != null)
                throw ThrowOnPersonalRead();

            var store = qe.EntityName == "userqueryvisualization" ? _personalCharts
                : qe.EntityName == "savedqueryvisualization" ? _systemCharts
                : null;
            if (store == null)
                return new EntityCollection();

            IEnumerable<Entity> rows = store.Values;
            foreach (var cond in qe.Criteria.Conditions)
            {
                var expected = cond.Values.FirstOrDefault();
                rows = rows.Where(r => MatchesCondition(r, cond.AttributeName, expected));
            }

            if (qe.TopCount.HasValue)
                rows = rows.Take(qe.TopCount.Value);

            return new EntityCollection(rows.Select(CloneEntity).ToList());
        }

        public OrganizationResponse Execute(OrganizationRequest request) => DraftFixture.TryRead(this, request) ?? request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = new[] { _accountMeta } }
            },
            RetrieveEntityRequest req when string.Equals(req.LogicalName, "account", StringComparison.OrdinalIgnoreCase) =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = _accountMeta } },
            RetrieveEntityRequest req =>
                throw new FaultException($"Could not find entity '{req.LogicalName}'."),
            _ => new OrganizationResponse()
        };

        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }

        private static bool MatchesCondition(Entity row, string attr, object? expected)
        {
            if (!row.Contains(attr)) return false;
            var actual = row[attr];
            if (actual is EntityReference er && expected is Guid g) return er.Id == g;
            if (actual is Guid ag && expected is Guid eg) return ag == eg;
            if (actual is string sa && expected is string se) return string.Equals(sa, se, StringComparison.OrdinalIgnoreCase);
            return Equals(actual, expected);
        }

        private static Entity CloneEntity(Entity src)
        {
            var copy = new Entity(src.LogicalName, src.Id);
            foreach (var kv in src.Attributes) copy[kv.Key] = kv.Value;
            return copy;
        }
    }
}
