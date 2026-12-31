using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Threading.Tasks;

using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public class McpToolBasicCoverageTests
{
    private static McpDryRunOptions DryRunOptions() => new() { DryRun = true };

    [TestMethod]
    public async Task UpsertRecords_MissingEntityName_ReturnsError()
    {
        var tool = new UpsertRecordsTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.upsert_records("", "[]");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "entity_name is required");
    }

    [TestMethod]
    public async Task UpsertRecords_MissingRecordsJson_ReturnsError()
    {
        var tool = new UpsertRecordsTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.upsert_records("account", "");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "records_json or records_file_path is required");
        StringAssert.Contains(result.GetText(), "records_file_path");
    }

    [TestMethod]
    public void ManageTable_StrictUpdate_WithoutName_ReturnsError()
    {
        var tool = new ManageTableTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext()) { RequestedAction = "update" };
        var result = tool.manage_table(display_name: "New Table", display_collection_name: "New Tables");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "name is required when action='update'");
    }

    [TestMethod]
    public async Task ManageSchema_InvalidColumnAction_HintIncludesUndo()
    {
        var tool = new ManageSchemaTool(null!);
        var result = await tool.InvokeAsync(resource: "column", action: "bogus");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "'undo'");
    }

    [TestMethod]
    public async Task GenerateDemoData_MissingEntityName_ReturnsError()
    {
        var tool = new GenerateDemoDataTool(null!, new McpDryRunOptions());

        var result = await tool.generate_demo_data(null!, "", "2026-01-01", "2026-01-31");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "entity_name is required");
    }

    [TestMethod]
    public async Task GenerateDemoData_MissingDates_ReturnsError()
    {
        var tool = new GenerateDemoDataTool(null!, new McpDryRunOptions());

        var result = await tool.generate_demo_data(null!, "account", "", "");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "from_date and to_date are required");
    }

    [TestMethod]
    public async Task GenerateDemoData_InvalidDateRange_ReturnsError()
    {
        var tool = new GenerateDemoDataTool(null!, new McpDryRunOptions());

        var result = await tool.generate_demo_data(null!, "account", "2026-02-01", "2026-01-01");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "must be >= from_date");
    }

    [TestMethod]
    public async Task GenerateDemoData_MissingWorkspaceFolder_ReturnsError()
    {
        var tool = new GenerateDemoDataTool(null!, new McpDryRunOptions());

        // workspace_folder param removed (workspace auto-resolved from MCP roots,
        // cwd fallback when roots unavailable) — a null server no longer fails
        // workspace resolution; the tool proceeds and errors downstream on the
        // null ServiceClient.
        var result = await tool.generate_demo_data(null!, "account", "2026-01-01", "2026-01-31");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "Error");
    }

    [TestMethod]
    public async Task GenerateDemoData_CountAboveLimit_ReturnsError()
    {
        var tool = new GenerateDemoDataTool(null!, new McpDryRunOptions());

        var result = await tool.generate_demo_data(null!, "account", "2026-01-01", "2026-01-31", count: 501);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "exceeds maximum 500");
    }

    [TestMethod]
    public async Task ManageApp_InvalidAction_ReturnsError()
    {
        var tool = new ManageAppTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.manage_app(null!, action: "not_an_action");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "Invalid action");
    }

    [TestMethod]
    public async Task ManageApp_DetailWithoutApp_ReturnsError()
    {
        var tool = new ManageAppTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.manage_app(null!, action: "detail", app: "");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "app is required");
    }

    [TestMethod]
    public async Task ManageApp_CreateWithoutSolution_ReturnsError()
    {
        var tool = new ManageAppTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.manage_app(null!, action: "create", display_name: "Demo App");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "solution_name is required");
    }

    [TestMethod]
    public async Task ManageApp_CreateWithoutDisplayName_ReturnsError()
    {
        var tool = new ManageAppTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.manage_app(null!, action: "create", solution_name: "DemoSolution");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "display_name is required");
    }

    [TestMethod]
    public async Task ManageRibbon_MissingAction_ReturnsError()
    {
        var tool = new ManageRibbonTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.manage_ribbon(null!, action: "");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "action is required");
    }

    [TestMethod]
    public async Task ManageRibbon_InvalidAction_ReturnsError()
    {
        var tool = new ManageRibbonTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.manage_ribbon(null!, action: "not_an_action");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "Invalid action");
    }

    [TestMethod]
    public async Task ManageRibbon_DetailWithoutEntity_ReturnsError()
    {
        var tool = new ManageRibbonTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.manage_ribbon(null!, action: "detail", entity_name: "");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "entity_name is required");
    }

    [TestMethod]
    public async Task ManageRibbon_UpdateWithoutEntity_ReturnsError()
    {
        var tool = new ManageRibbonTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = await tool.manage_ribbon(null!, action: "update", entity_name: "");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "entity_name is required");
    }

    [TestMethod]
    public void ManageTable_NoLogicalNameNoCreateFields_ReturnsError()
    {
        var tool = new ManageTableTool(null!, DryRunOptions(), DryRunTestHelpers.BlockedContext());

        var result = tool.manage_table();

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.GetText(), "logical_name is required");
    }

    [TestMethod]
    public async Task GetContext_ParseUrl_MakerAppTableAndEntityColonGuid_RunOfflineWithoutConnection()
    {
        var envId = Guid.NewGuid().ToString("D");
        var appId = Guid.NewGuid().ToString("D");
        var tableId = Guid.NewGuid().ToString("D");
        var recId = Guid.NewGuid().ToString("D");

        // Null connection resolver proves offline URLs never trigger OAuth/connection resolution.
        var tool = new GetContextTool(null!);

        var appResult = await tool.InvokeAsync("parse_url", $"https://make.powerapps.com/environments/{envId}/apps/{appId}");
        Assert.IsFalse(appResult.IsError == true);
        Assert.AreEqual("appmodule", appResult.StructuredContent!.Value.GetProperty("entityName").GetString());
        Assert.AreEqual(appId, appResult.StructuredContent!.Value.GetProperty("recordId").GetString());
        Assert.AreEqual(envId, appResult.StructuredContent!.Value.GetProperty("environmentId").GetString());

        var tableResult = await tool.InvokeAsync("parse_url", $"https://make.powerapps.com/environments/{envId}/entities/{tableId}");
        Assert.IsFalse(tableResult.IsError == true);
        Assert.AreEqual("entity", tableResult.StructuredContent!.Value.GetProperty("entityName").GetString());
        Assert.AreEqual(tableId, tableResult.StructuredContent!.Value.GetProperty("recordId").GetString());

        var colonResult = await tool.InvokeAsync("parse_url", $"account:{recId}");
        Assert.IsFalse(colonResult.IsError == true);
        Assert.AreEqual("account", colonResult.StructuredContent!.Value.GetProperty("entityName").GetString());
        Assert.AreEqual(recId, colonResult.StructuredContent!.Value.GetProperty("recordId").GetString());
        Assert.AreEqual("entity:guid", colonResult.StructuredContent!.Value.GetProperty("source").GetString());

        Assert.IsFalse(ParseRecordUrlTool.NeedsOrgService($"account:{recId}"));
        Assert.IsTrue(ParseRecordUrlTool.NeedsOrgService($"https://org.crm.dynamics.com/api/data/v9.2/accounts({recId})"));
        Assert.IsTrue(ParseRecordUrlTool.NeedsOrgService($"https://org.crm.dynamics.com/main.aspx?etc=1&id={recId}"));
        Assert.IsFalse(ParseRecordUrlTool.NeedsOrgService($"https://org.crm.dynamics.com/main.aspx?etn=account&id={recId}"));
    }

    [TestMethod]
    public void GetBusinessRules_StatusAll_IsAcceptedBeforeEntityCheck()
    {
        var tool = new GetBusinessRulesTool(null!);

        var result = tool.get_business_rules(entity_name: "", status: "all");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "entity_name is required");
    }
}
