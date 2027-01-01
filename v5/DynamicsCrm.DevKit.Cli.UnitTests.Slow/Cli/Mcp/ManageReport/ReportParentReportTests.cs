#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageReport;

[TestClass]
public sealed class ReportParentReportTests
{
    private string _root = "";

    [TestInitialize]
    public void Init()
    {
        _root = Path.Combine(Path.GetTempPath(), "devkit-rpt-parent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private ManageReportTool CreateTool(FakeSdkClient fake, bool dryRun = false)
    {
        var tool = new ManageReportTool(fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun), new FakeConnInfo())
        {
            _envFolder = "dev",
            _workspaceFolder = _root
        };
        return tool;
    }

    // ── MCP Schema ────────────────────────────────────────────────────────

    [TestMethod]
    public void ManageAssets_Schema_ExposesParentReport()
    {
        var tool = new Tool
        {
            Name = "manage_assets",
            InputSchema = JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = new { resource = new { type = "string" }, action = new { type = "string" }, payload = new { type = "object" } }
            })
        };
        McpInputSchemaEnricher.Enrich(tool);
        var props = JsonNode.Parse(tool.InputSchema.GetRawText())!["properties"]!["payload"]!["properties"]!.AsObject();
        Assert.IsTrue(props.ContainsKey("parent_report"));
    }

    // ── MCP Set, Detail, Clear, ReportLinks, Backup & Undo ────────────────

    [TestMethod]
    public async Task ManageReport_SetClearDetailAndUndo_ParentReport_WorksEndToEnd()
    {
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var linkId = Guid.NewGuid();
        EntityReference? currentParent = null;
        var updates = new List<Entity>();

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "report")
                {
                    var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "reportid");
                    var requestedId = idCond?.Values.FirstOrDefault() is Guid g ? g : Guid.Empty;
                    if (requestedId == childId)
                    {
                        var child = new Entity("report", childId)
                        {
                            ["name"] = "Invoice Subreport",
                            ["filename"] = "InvoiceSub.rdl",
                            ["languagecode"] = 1033,
                            ["ismanaged"] = false,
                            ["iscustomizable"] = new BooleanManagedProperty(true),
                            ["bodytext"] = "<Report/>"
                        };
                        if (currentParent != null) child["parentreportid"] = currentParent;
                        return new EntityCollection([child]);
                    }
                    if (requestedId == parentId)
                    {
                        return new EntityCollection([
                            new Entity("report", parentId)
                            {
                                ["name"] = "Invoice Master",
                                ["filename"] = "InvoiceMaster.rdl",
                                ["languagecode"] = 1033,
                                ["ismanaged"] = false
                            }
                        ]);
                    }
                    return new EntityCollection();
                }
                if (q is FetchExpression fe && fe.Query.Contains("InvoiceMaster.rdl", StringComparison.OrdinalIgnoreCase))
                {
                    return new EntityCollection([
                        new Entity("report", parentId)
                        {
                            ["name"] = "Invoice Master",
                            ["filename"] = "InvoiceMaster.rdl",
                            ["languagecode"] = 1033
                        }
                    ]);
                }
                if (q is QueryExpression lq && lq.EntityName == "reportlink")
                {
                    if (currentParent == null) return new EntityCollection();
                    return new EntityCollection([
                        new Entity("reportlink", linkId)
                        {
                            ["reportid"] = new EntityReference("report", parentId) { Name = "Invoice Master" },
                            ["linkedreportid"] = new EntityReference("report", childId) { Name = "Invoice Subreport" },
                            ["linkedreportname"] = "InvoiceSub",
                            ["linktypecode"] = new OptionSetValue(2)
                        }
                    ]);
                }
                return new EntityCollection();
            },
            OnUpdate = e =>
            {
                updates.Add(e);
                if (e.Attributes.ContainsKey("parentreportid"))
                {
                    var val = e.GetAttributeValue<EntityReference>("parentreportid");
                    currentParent = val != null ? new EntityReference("report", val.Id) { Name = "Invoice Master" } : null;
                }
            }
        };

        var tool = CreateTool(fake);

        // 1. Set parent_report by filename -> sets parentreportid, returns parentReportId/Name + reportLinks + backupPath
        var setRes = await tool.manage_report(null!, action: "update", report_id: childId.ToString("D"), parent_report: "InvoiceMaster.rdl");
        Assert.IsFalse(setRes.IsError == true, Text(setRes));
        Assert.AreEqual(1, updates.Count);
        Assert.AreEqual(parentId, updates[0].GetAttributeValue<EntityReference>("parentreportid")?.Id);

        var setJson = setRes.StructuredContent!.Value;
        Assert.AreEqual(parentId.ToString(), setJson.GetProperty("parentReportId").GetString());
        Assert.AreEqual("Invoice Master", setJson.GetProperty("parentReportName").GetString());
        Assert.AreEqual(1, setJson.GetProperty("reportLinks").GetArrayLength());
        Assert.AreEqual("SubReport", setJson.GetProperty("reportLinks")[0].GetProperty("linkType").GetString());
        var backupBeforeSet = setJson.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupBeforeSet));

        // 2. detail returns parentReportId, parentReportName, and reportLinks on reports[0] without duplicating at root
        var detailRes = await tool.manage_report(null!, action: "detail", report_id: childId.ToString("D"));
        Assert.IsFalse(detailRes.IsError == true, Text(detailRes));
        var detailJson = detailRes.StructuredContent!.Value;
        Assert.IsFalse(detailJson.TryGetProperty("parentReportId", out _));
        Assert.IsFalse(detailJson.TryGetProperty("reportLinks", out _));
        var detailEntry = detailJson.GetProperty("reports")[0];
        Assert.AreEqual(parentId.ToString(), detailEntry.GetProperty("parentReportId").GetString());
        Assert.AreEqual("Invoice Master", detailEntry.GetProperty("parentReportName").GetString());
        Assert.AreEqual(1, detailEntry.GetProperty("reportLinks").GetArrayLength());

        // 3. Clear parent_report with "none" -> sets parentreportid = null and saves backup with previous parentId
        updates.Clear();
        var clearRes = await tool.manage_report(null!, action: "update", report_id: childId.ToString("D"), parent_report: "none");
        Assert.IsFalse(clearRes.IsError == true, Text(clearRes));
        Assert.AreEqual(1, updates.Count);
        Assert.IsTrue(updates[0].Attributes.ContainsKey("parentreportid"));
        Assert.IsNull(updates[0]["parentreportid"]);
        var backupBeforeClear = clearRes.StructuredContent!.Value.GetProperty("backupPath").GetString()!;

        // 4. Undo the clear -> restores previous parentreportid (parentId)
        updates.Clear();
        var undoClearRes = await tool.manage_report(null!, action: "undo", backup_path: backupBeforeClear);
        Assert.IsFalse(undoClearRes.IsError == true, Text(undoClearRes));
        Assert.AreEqual(1, updates.Count);
        Assert.AreEqual(parentId, updates[0].GetAttributeValue<EntityReference>("parentreportid")?.Id);

        // 5. Undo the original set -> restores parentreportid = null
        updates.Clear();
        var undoSetRes = await tool.manage_report(null!, action: "undo", backup_path: backupBeforeSet);
        Assert.IsFalse(undoSetRes.IsError == true, Text(undoSetRes));
        Assert.AreEqual(1, updates.Count);
        Assert.IsTrue(updates[0].Attributes.ContainsKey("parentreportid"));
        Assert.IsNull(updates[0]["parentreportid"]);
    }

    [TestMethod]
    public async Task ManageReport_UpdateParentReport_RejectsManagedMissingSelfAndCycle()
    {
        var reportA = Guid.NewGuid();
        var reportB = Guid.NewGuid();
        var managedReport = Guid.NewGuid();
        var missingParent = Guid.NewGuid();
        var updateCalled = false;

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "report")
                {
                    var id = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "reportid")?.Values.FirstOrDefault() is Guid g ? g : Guid.Empty;
                    if (id == reportA)
                        return new EntityCollection([new Entity("report", reportA) { ["name"] = "Report A", ["filename"] = "A.rdl", ["languagecode"] = 1033, ["ismanaged"] = false }]);
                    if (id == reportB)
                        return new EntityCollection([new Entity("report", reportB) { ["name"] = "Report B", ["filename"] = "B.rdl", ["languagecode"] = 1033, ["ismanaged"] = false, ["parentreportid"] = new EntityReference("report", reportA) }]);
                    if (id == managedReport)
                        return new EntityCollection([new Entity("report", managedReport) { ["name"] = "Managed Report", ["filename"] = "M.rdl", ["languagecode"] = 1033, ["ismanaged"] = true }]);
                }
                return new EntityCollection();
            },
            OnUpdate = _ => updateCalled = true
        };

        var tool = CreateTool(fake);

        // Managed target report rejected
        var managedRes = await tool.manage_report(null!, action: "update", report_id: managedReport.ToString("D"), parent_report: reportA.ToString("D"));
        Assert.IsTrue(managedRes.IsError == true);
        StringAssert.Contains(Text(managedRes), "managed");

        // Missing parent rejected
        var missingRes = await tool.manage_report(null!, action: "update", report_id: reportA.ToString("D"), parent_report: missingParent.ToString("D"));
        Assert.IsTrue(missingRes.IsError == true);
        StringAssert.Contains(Text(missingRes), "not found");

        // Self-parent rejected
        var selfRes = await tool.manage_report(null!, action: "update", report_id: reportA.ToString("D"), parent_report: reportA.ToString("D"));
        Assert.IsTrue(selfRes.IsError == true);
        StringAssert.Contains(Text(selfRes), "own parent");

        // Cycle (A -> B where B already has parent A) rejected
        var cycleRes = await tool.manage_report(null!, action: "update", report_id: reportA.ToString("D"), parent_report: reportB.ToString("D"));
        Assert.IsTrue(cycleRes.IsError == true);
        StringAssert.Contains(Text(cycleRes), "cycle");

        Assert.IsFalse(updateCalled, "No Update call should be issued on validation errors");
    }

    // ── CLI validation & TaskUploadReport ─────────────────────────────────

    [TestMethod]
    public void ReportCommand_ValidatesParentOption()
    {
        var dsWithParent = new ReportCommandArgs { Type = "dataset", ParentReport = "Master" };
        Assert.ThrowsExactly<DevKitValidationException>(() => ReportCommand.ValidateOptionsForType(dsWithParent, "dataset"));

        var dlWithParent = new ReportCommandArgs { Type = "download", ParentReport = "Master" };
        Assert.ThrowsExactly<DevKitValidationException>(() => ReportCommand.ValidateOptionsForType(dlWithParent, "download"));

        // Valid upload with --reportid + --parent only (no --file)
        var uploadArgs = new ReportCommandArgs
        {
            Type = "upload",
            ReportId = Guid.NewGuid().ToString("D"),
            ParentReport = "Master Report"
        };
        ReportCommand.ValidateOptionsForType(uploadArgs, "upload");
        ReportCommand.ValidateReportIdRules(uploadArgs, "upload");
    }

    [TestMethod]
    public async Task TaskUploadReport_CreateWithParent_SetsParentReportId_AndFailsOnMissingParent()
    {
        var parentId = Guid.NewGuid();
        var createdId = Guid.NewGuid();
        Entity? createdEntity = null;

        var rdlPath = Path.Combine(_root, "SubReport.rdl");
        await File.WriteAllTextAsync(rdlPath, "<Report xmlns=\"http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition\"><Body/></Report>");

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("Invoice Master", StringComparison.OrdinalIgnoreCase))
                {
                    return new EntityCollection([
                        new Entity("report", parentId)
                        {
                            ["name"] = "Invoice Master",
                            ["filename"] = "InvoiceMaster.rdl",
                            ["languagecode"] = 1033,
                            ["ismanaged"] = false
                        }
                    ]);
                }
                return new EntityCollection();
            },
            OnCreate = e =>
            {
                createdEntity = e;
                return createdId;
            }
        };

        // 1. Missing parent fails fast before creating report
        var badTask = new TaskUploadReport(new CommandLineArgs
        {
            CreateReport = true,
            File = rdlPath,
            Language = "1033",
            ParentReport = "NonExistentParent",
            ServiceClient = fake.Client
        }, new JsonUploadReport()) { CurrentDirectory = _root };
        await badTask.RunAsync();
        Assert.IsFalse(badTask.IsOk);
        StringAssert.Contains(badTask.ErrorMessage, "not found");
        Assert.IsNull(createdEntity);

        // 2. Valid parent name sets parentreportid on created report
        var okTask = new TaskUploadReport(new CommandLineArgs
        {
            CreateReport = true,
            File = rdlPath,
            Language = "1033",
            ParentReport = "Invoice Master",
            ServiceClient = fake.Client
        }, new JsonUploadReport()) { CurrentDirectory = _root };
        await okTask.RunAsync();
        Assert.IsTrue(okTask.IsOk, okTask.ErrorMessage);
        Assert.IsNotNull(createdEntity);
        Assert.AreEqual(parentId, createdEntity.GetAttributeValue<EntityReference>("parentreportid")?.Id);
    }

    [TestMethod]
    public async Task TaskUploadReport_FastDeploy_SetsClearsAndRejectsSelfParent()
    {
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        EntityReference? currentParent = null;
        var updates = new List<Entity>();

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains(childId.ToString(), StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("report", childId) { ["name"] = "Child", ["filename"] = "Child.rdl", ["languagecode"] = 1033, ["ismanaged"] = false }]);
                    if (fe.Query.Contains(parentId.ToString(), StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("report", parentId) { ["name"] = "Parent", ["filename"] = "Parent.rdl", ["languagecode"] = 1033, ["ismanaged"] = false }]);
                }
                return new EntityCollection();
            },
            OnRetrieve = (name, id, _) =>
            {
                var entity = new Entity("report", id)
                {
                    ["bodytext"] = "<Report/>",
                    ["iscustomizable"] = new BooleanManagedProperty(true),
                    ["ispersonal"] = false
                };
                if (id == childId && currentParent != null)
                    entity["parentreportid"] = currentParent;
                return entity;
            },
            OnUpdate = e =>
            {
                updates.Add(e);
                if (e.Attributes.ContainsKey("parentreportid"))
                    currentParent = e.GetAttributeValue<EntityReference>("parentreportid");
            }
        };

        // 1. Set parent by GUID
        var setTask = new TaskUploadReport(new CommandLineArgs
        {
            ReportId = childId,
            ParentReport = parentId.ToString("D"),
            ServiceClient = fake.Client
        }, new JsonUploadReport()) { CurrentDirectory = _root };
        await setTask.RunAsync();
        Assert.IsTrue(setTask.IsOk, setTask.ErrorMessage);
        Assert.AreEqual(1, updates.Count);
        Assert.AreEqual(parentId, updates[0].GetAttributeValue<EntityReference>("parentreportid")?.Id);

        // 2. Clear parent with "none"
        updates.Clear();
        var clearTask = new TaskUploadReport(new CommandLineArgs
        {
            ReportId = childId,
            ParentReport = "none",
            ServiceClient = fake.Client
        }, new JsonUploadReport()) { CurrentDirectory = _root };
        await clearTask.RunAsync();
        Assert.IsTrue(clearTask.IsOk, clearTask.ErrorMessage);
        Assert.AreEqual(1, updates.Count);
        Assert.IsNull(updates[0]["parentreportid"]);

        // 3. Self-parent rejected
        updates.Clear();
        var selfTask = new TaskUploadReport(new CommandLineArgs
        {
            ReportId = childId,
            ParentReport = childId.ToString("D"),
            ServiceClient = fake.Client
        }, new JsonUploadReport()) { CurrentDirectory = _root };
        await selfTask.RunAsync();
        Assert.IsFalse(selfTask.IsOk);
        StringAssert.Contains(selfTask.ErrorMessage, "own parent");
        Assert.AreEqual(0, updates.Count);
    }

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://parent-report-test.example.invalid");
        public string ConnectedOrgFriendlyName => "Parent Report Test";
        public string ConnectedOrgUniqueName => "parentreporttest";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "dev";
    }
}
