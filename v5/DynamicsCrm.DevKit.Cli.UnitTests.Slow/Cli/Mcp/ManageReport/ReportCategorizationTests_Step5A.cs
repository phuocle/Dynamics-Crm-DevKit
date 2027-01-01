#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Report;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageReport;

[TestClass]
public sealed class ReportCategorizationTests_Step5A
{
    private string _root = "";

    [TestInitialize]
    public void Init()
    {
        _root = Path.Combine(Path.GetTempPath(), "devkit-rpt-step5a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    // ── L417.2: Category parsing & formatting ────────────────────────────

    [TestMethod]
    public void ParseCategories_AcceptsCodesAndStandardNames_DistinguishesNullFromEmpty_RejectsInvalidAndDuplicates()
    {
        var (okNull, nullCodes, _) = ReportCategoryAndSolutionHelper.ParseCategories(null);
        Assert.IsTrue(okNull);
        Assert.IsNull(nullCodes);

        var (okEmpty, emptyCodes, _) = ReportCategoryAndSolutionHelper.ParseCategories([]);
        Assert.IsTrue(okEmpty);
        Assert.IsNotNull(emptyCodes);
        Assert.AreEqual(0, emptyCodes.Count);

        var (okValid, validCodes, _) = ReportCategoryAndSolutionHelper.ParseCategories(
            ["4", "Sales Reports", "service", "marketing_reports"]);
        Assert.IsTrue(okValid);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, validCodes!);
        CollectionAssert.AreEqual(
            new[] { "Sales Reports", "Service Reports", "Marketing Reports", "Administrative Reports" },
            ReportCategoryAndSolutionHelper.FormatCategoryCodes(validCodes));

        var (okDupNum, _, errDupNum) = ReportCategoryAndSolutionHelper.ParseCategories(["2", "2"]);
        Assert.IsFalse(okDupNum);
        StringAssert.Contains(errDupNum, "Duplicate");

        var (okDupAlias, _, errDupAlias) = ReportCategoryAndSolutionHelper.ParseCategories(["1", "Sales Reports"]);
        Assert.IsFalse(okDupAlias);
        StringAssert.Contains(errDupAlias, "Duplicate");

        var (okOutOfRange, _, errOutOfRange) = ReportCategoryAndSolutionHelper.ParseCategories(["5"]);
        Assert.IsFalse(okOutOfRange);
        StringAssert.Contains(errOutOfRange, "Invalid report category");

        var (okZero, _, errZero) = ReportCategoryAndSolutionHelper.ParseCategories(["0"]);
        Assert.IsFalse(okZero);
        StringAssert.Contains(errZero, "Invalid report category");

        var (okEmptyToken, _, errEmptyToken) = ReportCategoryAndSolutionHelper.ParseCategories(["1", " "]);
        Assert.IsFalse(okEmptyToken);
        StringAssert.Contains(errEmptyToken, "Invalid report category");
    }

    // ── L417.2: Detail reads categories & update diffs [1,2] -> [2,3] ───

    [TestMethod]
    public async Task ManageReport_DetailReadsCategories_AndUpdateDiffs12To23_WithoutTouchingKeptOrRdlOrOtherLinks()
    {
        var reportId = Guid.NewGuid();
        var cat1Id = Guid.NewGuid();
        var cat2Id = Guid.NewGuid();
        var catRows = new List<Entity>
        {
            new("reportcategory", cat1Id) { ["categorycode"] = new OptionSetValue(1) },
            new("reportcategory", cat2Id) { ["categorycode"] = new OptionSetValue(2) }
        };
        var visRows = new List<Entity>
        {
            new("reportvisibility", Guid.NewGuid()) { ["visibilitycode"] = new OptionSetValue(1) }
        };
        var entRows = new List<Entity>
        {
            new("reportentity", Guid.NewGuid()) { ["objecttypecode"] = "account" }
        };

        var reportUpdates = 0;
        var reportCreates = 0;
        var created = new List<Entity>();
        var deleted = new List<(string EntityName, Guid Id)>();

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q => q switch
            {
                QueryExpression qe when qe.EntityName == "report" => new EntityCollection([
                    new Entity("report", reportId)
                    {
                        ["name"] = "R1",
                        ["filename"] = "R1.rdl",
                        ["languagecode"] = 1033,
                        ["ismanaged"] = false,
                        ["iscustomizable"] = new BooleanManagedProperty(true),
                        ["ispersonal"] = false,
                        ["bodytext"] = "<Report>OriginalRDL</Report>"
                    }
                ]),
                QueryExpression qe when qe.EntityName == "reportcategory" => new EntityCollection(catRows.ToList()),
                QueryExpression qe when qe.EntityName == "reportvisibility" => new EntityCollection(visRows.ToList()),
                QueryExpression qe when qe.EntityName == "reportentity" => new EntityCollection(entRows.ToList()),
                FetchExpression fe when fe.Query.Contains("languagelocale", StringComparison.OrdinalIgnoreCase) =>
                    new EntityCollection([new Entity("languagelocale", Guid.NewGuid()) { ["language"] = "English" }]),
                _ => new EntityCollection()
            },
            OnUpdate = _ => reportUpdates++,
            OnCreate = e =>
            {
                e.Id = Guid.NewGuid();
                if (e.LogicalName == "report") reportCreates++;
                created.Add(e);
                if (e.LogicalName == "reportcategory") catRows.Add(e);
                return e.Id;
            },
            OnDelete = (name, id) =>
            {
                deleted.Add((name, id));
                if (name == "reportcategory") catRows.RemoveAll(r => r.Id == id);
            }
        };

        var tool = CreateTool(fake);

        // 1. detail reads categories & categoryCodes
        var detailRes = await tool.manage_report(null!, action: "detail", report_id: reportId.ToString("D"));
        Assert.IsFalse(detailRes.IsError == true, Text(detailRes));
        var detailReport = Data(detailRes).GetProperty("reports")[0];
        CollectionAssert.AreEqual(
            new[] { "Sales Reports", "Service Reports" },
            detailReport.GetProperty("categories").EnumerateArray().Select(e => e.GetString()).ToList());
        CollectionAssert.AreEqual(
            new[] { 1, 2 },
            detailReport.GetProperty("categoryCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());

        // 2. Replace [1, 2] with [2, 3]: ONLY delete 1, ONLY create 3, KEEP 2, 0 report updates/creates, 0 visibility/entity touches
        var updateRes = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            categories: ["2", "3"]);
        Assert.IsFalse(updateRes.IsError == true, Text(updateRes));
        Assert.AreEqual(0, reportUpdates, "RDL/report entity must not be updated when only categories change.");
        Assert.AreEqual(0, reportCreates, "L417.1: update by ID must never create a new report.");
        Assert.AreEqual(1, deleted.Count);
        Assert.AreEqual(("reportcategory", cat1Id), deleted[0]);
        Assert.IsFalse(deleted.Any(d => d.Id == cat2Id), "Existing category 2 link must be kept untouched.");
        Assert.AreEqual(1, created.Count);
        Assert.AreEqual("reportcategory", created[0].LogicalName);
        Assert.AreEqual(3, created[0].GetAttributeValue<OptionSetValue>("categorycode").Value);
        Assert.AreEqual(reportId, created[0].GetAttributeValue<EntityReference>("reportid").Id);
        Assert.IsFalse(created.Any(e => e.LogicalName is "reportvisibility" or "reportentity"));
        Assert.IsFalse(deleted.Any(d => d.EntityName is "reportvisibility" or "reportentity"));

        var updateJson = Data(updateRes);
        var syncJson = updateJson.GetProperty("categorySync");
        CollectionAssert.AreEqual(new[] { 1 }, syncJson.GetProperty("removedCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());
        CollectionAssert.AreEqual(new[] { 3 }, syncJson.GetProperty("addedCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());
        CollectionAssert.AreEqual(new[] { 2 }, syncJson.GetProperty("keptCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());

        // 3. Idempotent repeat call with [2, 3] (via category_codes alias) -> 0 writes
        created.Clear();
        deleted.Clear();
        reportUpdates = 0;
        var repeatRes = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            category_codes: ["Service Reports", "Marketing Reports"]);
        Assert.IsFalse(repeatRes.IsError == true, Text(repeatRes));
        Assert.AreEqual("no_change", Data(repeatRes).GetProperty("status").GetString());
        Assert.AreEqual(0, created.Count);
        Assert.AreEqual(0, deleted.Count);
        Assert.AreEqual(0, reportUpdates);

        // 4. Omitting categories (null) while updating description preserves existing categories (0 reportcategory writes)
        var descOnlyRes = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            description: "Updated description");
        Assert.IsFalse(descOnlyRes.IsError == true, Text(descOnlyRes));
        Assert.AreEqual(1, reportUpdates);
        Assert.AreEqual(0, created.Count);
        Assert.AreEqual(0, deleted.Count);
        CollectionAssert.AreEquivalent(new[] { 2, 3 }, catRows.Select(r => r.GetAttributeValue<OptionSetValue>("categorycode").Value).ToList());

        // 5. Explicit empty array [] removes all categories without touching report entity
        reportUpdates = 0;
        var clearRes = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            categories: []);
        Assert.IsFalse(clearRes.IsError == true, Text(clearRes));
        Assert.AreEqual(0, reportUpdates);
        Assert.AreEqual(2, deleted.Count);
        Assert.AreEqual(0, created.Count);
        Assert.AreEqual(0, catRows.Count);
    }

    // ── L417.2: Invalid / duplicate / managed / both params / dry_run ────

    [TestMethod]
    public async Task ManageReport_Categories_BlocksInvalidDuplicateManagedAndSupportsDryRun_WithZeroWrites()
    {
        var reportId = Guid.NewGuid();
        var managedReportId = Guid.NewGuid();
        var catRows = new List<Entity>
        {
            new("reportcategory", Guid.NewGuid()) { ["categorycode"] = new OptionSetValue(1) },
            new("reportcategory", Guid.NewGuid()) { ["categorycode"] = new OptionSetValue(2) }
        };
        var writeCount = 0;

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "report")
                {
                    var reqId = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "reportid")?.Values.FirstOrDefault() as Guid?;
                    if (reqId == managedReportId)
                    {
                        return new EntityCollection([
                            new Entity("report", managedReportId)
                            {
                                ["name"] = "ManagedR1",
                                ["filename"] = "ManagedR1.rdl",
                                ["languagecode"] = 1033,
                                ["ismanaged"] = true,
                                ["iscustomizable"] = new BooleanManagedProperty(true),
                                ["ispersonal"] = false,
                                ["bodytext"] = "<Report/>"
                            }
                        ]);
                    }
                    return new EntityCollection([
                        new Entity("report", reportId)
                        {
                            ["name"] = "R1",
                            ["filename"] = "R1.rdl",
                            ["languagecode"] = 1033,
                            ["ismanaged"] = false,
                            ["iscustomizable"] = new BooleanManagedProperty(true),
                            ["ispersonal"] = false,
                            ["bodytext"] = "<Report/>"
                        }
                    ]);
                }
                if (q is QueryExpression cqe && cqe.EntityName == "reportcategory")
                    return new EntityCollection(catRows.ToList());
                return new EntityCollection();
            },
            OnUpdate = _ => writeCount++,
            OnCreate = _ => { writeCount++; return Guid.NewGuid(); },
            OnDelete = (_, _) => writeCount++
        };

        var tool = CreateTool(fake);

        // Invalid category code -> blocked, 0 writes
        var invalidRes = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            categories: ["1", "99"]);
        Assert.IsTrue(invalidRes.IsError == true);
        StringAssert.Contains(Text(invalidRes), "Invalid report category");
        Assert.AreEqual(0, writeCount);

        // Duplicate category code -> blocked, 0 writes
        var dupRes = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            categories: ["2", "Service Reports"]);
        Assert.IsTrue(dupRes.IsError == true);
        StringAssert.Contains(Text(dupRes), "Duplicate report category");
        Assert.AreEqual(0, writeCount);

        // Both categories and category_codes -> blocked, 0 writes
        var bothRes = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            categories: ["1"], category_codes: ["2"]);
        Assert.IsTrue(bothRes.IsError == true);
        Assert.AreEqual(0, writeCount);

        // Managed report -> blocked, 0 writes
        var managedRes = await tool.manage_report(null!, action: "update", report_id: managedReportId.ToString("D"),
            categories: ["2", "3"]);
        Assert.IsTrue(managedRes.IsError == true);
        StringAssert.Contains(Text(managedRes), "managed");
        Assert.AreEqual(0, writeCount);

        // Dry run -> not_executed, planned diff returned, 0 writes
        var dryTool = CreateTool(fake, dryRun: true);
        var dryRes = await dryTool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            categories: ["2", "3"]);
        Assert.IsFalse(dryRes.IsError == true, Text(dryRes));
        Assert.AreEqual("not_executed", Data(dryRes).GetProperty("status").GetString());
        var plannedSync = Data(dryRes).GetProperty("categorySync");
        CollectionAssert.AreEqual(new[] { 1 }, plannedSync.GetProperty("pendingRemoveCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());
        CollectionAssert.AreEqual(new[] { 3 }, plannedSync.GetProperty("pendingAddCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());
        CollectionAssert.AreEqual(new[] { 2 }, plannedSync.GetProperty("keptCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());
        Assert.AreEqual(0, writeCount);
    }

    // ── L417.2: Mid-flight partial failure during category sync ─────────

    [TestMethod]
    public async Task ManageReport_Categories_MidFlightFailure_ReportsPartialProgressAndError()
    {
        var reportId = Guid.NewGuid();
        var cat1Id = Guid.NewGuid();
        var cat2Id = Guid.NewGuid();
        var catRows = new List<Entity>
        {
            new("reportcategory", cat1Id) { ["categorycode"] = new OptionSetValue(1) },
            new("reportcategory", cat2Id) { ["categorycode"] = new OptionSetValue(2) }
        };

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q => q switch
            {
                QueryExpression qe when qe.EntityName == "report" => new EntityCollection([
                    new Entity("report", reportId)
                    {
                        ["name"] = "R1",
                        ["filename"] = "R1.rdl",
                        ["languagecode"] = 1033,
                        ["ismanaged"] = false,
                        ["iscustomizable"] = new BooleanManagedProperty(true),
                        ["ispersonal"] = false,
                        ["bodytext"] = "<Report/>"
                    }
                ]),
                QueryExpression qe when qe.EntityName == "reportcategory" => new EntityCollection(catRows.ToList()),
                _ => new EntityCollection()
            },
            OnDelete = (name, id) =>
            {
                if (name == "reportcategory") catRows.RemoveAll(r => r.Id == id);
            },
            OnCreate = e =>
            {
                if (e.LogicalName == "reportcategory" && e.GetAttributeValue<OptionSetValue>("categorycode").Value == 3)
                    throw new InvalidOperationException("Simulated Dataverse create failure on category 3");
                return Guid.NewGuid();
            }
        };

        var tool = CreateTool(fake);
        var res = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            categories: ["2", "3"]);

        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(Text(res), "[Partial]");
        StringAssert.Contains(Text(res), "Simulated Dataverse create failure on category 3");

        var json = Data(res);
        Assert.AreEqual("partial", json.GetProperty("status").GetString());
        var sync = json.GetProperty("categorySync");
        CollectionAssert.AreEqual(new[] { 1 }, sync.GetProperty("removedCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());
        CollectionAssert.AreEqual(new[] { 2 }, sync.GetProperty("keptCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());
        CollectionAssert.AreEqual(new[] { 3 }, sync.GetProperty("pendingAddCodes").EnumerateArray().Select(e => e.GetInt32()).ToList());
        Assert.AreEqual("create", sync.GetProperty("failedOperation").GetString());
        Assert.AreEqual(3, sync.GetProperty("failedCode").GetInt32());
        StringAssert.Contains(sync.GetProperty("error").GetString(), "Simulated Dataverse create failure on category 3");
    }

    // ── L417.3: solution_name on update — add, alreadyInSolution (pair check), blocks, partial, dry_run ──

    [TestMethod]
    public async Task ManageReport_UpdateWithSolutionName_AddsComponentType31AfterUpdate_AndChecksObjectIdAndSolutionIdPair()
    {
        var reportId = Guid.NewGuid();
        var solutionAId = Guid.NewGuid();
        var solutionBId = Guid.NewGuid();
        var publisherId = Guid.NewGuid();

        var callOrder = new List<string>();
        var addRequests = new List<AddSolutionComponentRequest>();
        // Report is already in Solution A, NOT yet in Solution B
        var solutionComponents = new List<(Guid SolutionId, Guid ObjectId, int ComponentType)>
        {
            (solutionAId, reportId, 31)
        };

        var solutions = new List<Entity>
        {
            new("solution", solutionAId)
            {
                ["uniquename"] = "SolA",
                ["friendlyname"] = "Solution A",
                ["ismanaged"] = false,
                ["publisherid"] = new EntityReference("publisher", publisherId)
            },
            new("solution", solutionBId)
            {
                ["uniquename"] = "SolB",
                ["friendlyname"] = "Solution B",
                ["ismanaged"] = false,
                ["publisherid"] = new EntityReference("publisher", publisherId)
            }
        };

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "report")
                    {
                        return new EntityCollection([
                            new Entity("report", reportId)
                            {
                                ["name"] = "SalesSummary",
                                ["filename"] = "SalesSummary.rdl",
                                ["languagecode"] = 1033,
                                ["ismanaged"] = false,
                                ["iscustomizable"] = new BooleanManagedProperty(true),
                                ["ispersonal"] = false,
                                ["bodytext"] = "<Report/>"
                            }
                        ]);
                    }
                    if (qe.EntityName == "solution")
                        return FilterSolutions(solutions, qe);
                    if (qe.EntityName == "solutioncomponent")
                        return FilterSolutionComponents(solutionComponents, qe);
                }
                return new EntityCollection();
            },
            OnRetrieve = (entityName, id, _) => new Entity("publisher", publisherId)
            {
                ["customizationprefix"] = "dev",
                ["customizationoptionvalueprefix"] = 10000
            },
            OnUpdate = _ => callOrder.Add("update_report"),
            OnExecute = req =>
            {
                if (req is AddSolutionComponentRequest addReq)
                {
                    callOrder.Add($"add_solution:{addReq.SolutionUniqueName}");
                    addRequests.Add(addReq);
                    var targetSolId = addReq.SolutionUniqueName == "SolB" ? solutionBId : solutionAId;
                    solutionComponents.Add((targetSolId, addReq.ComponentId, addReq.ComponentType));
                    return new AddSolutionComponentResponse();
                }
                return new OrganizationResponse();
            }
        };

        var tool = CreateTool(fake);

        // 1. Update + add to Solution B (report is in SolA, NOT in SolB -> must add to SolB with ComponentType=31 after update)
        var addRes = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            description: "Desc 1", solution_name: "SolB");
        Assert.IsFalse(addRes.IsError == true, Text(addRes));
        CollectionAssert.AreEqual(new[] { "update_report", "add_solution:SolB" }, callOrder);
        Assert.AreEqual(1, addRequests.Count);
        Assert.AreEqual(reportId, addRequests[0].ComponentId);
        Assert.AreEqual(31, addRequests[0].ComponentType);
        Assert.AreEqual("SolB", addRequests[0].SolutionUniqueName);
        Assert.IsFalse(addRequests[0].AddRequiredComponents);

        var addJson = Data(addRes);
        Assert.AreEqual("SolB", addJson.GetProperty("solutionName").GetString());
        Assert.IsTrue(addJson.GetProperty("reportUpdated").GetBoolean());
        Assert.IsTrue(addJson.GetProperty("solutionAdded").GetBoolean());
        Assert.IsFalse(addJson.GetProperty("alreadyInSolution").GetBoolean());

        // 2. Call again with Solution B (already in SolB) -> idempotent, NO AddSolutionComponentRequest
        addRequests.Clear();
        callOrder.Clear();
        var alreadyRes = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            solution_name: "SolB");
        Assert.IsFalse(alreadyRes.IsError == true, Text(alreadyRes));
        Assert.AreEqual(0, addRequests.Count);
        Assert.AreEqual(0, callOrder.Count);
        var alreadyJson = Data(alreadyRes);
        Assert.AreEqual("no_change", alreadyJson.GetProperty("status").GetString());
        Assert.IsTrue(alreadyJson.GetProperty("alreadyInSolution").GetBoolean());
        Assert.IsFalse(alreadyJson.GetProperty("solutionAdded").GetBoolean());
    }

    [TestMethod]
    public async Task ManageReport_UpdateWithSolutionName_BlocksManagedSolutionPersonalReportAndSupportsDryRun_WithZeroWrites()
    {
        var orgReportId = Guid.NewGuid();
        var personalReportId = Guid.NewGuid();
        var managedSolId = Guid.NewGuid();
        var unmanagedSolId = Guid.NewGuid();
        var publisherId = Guid.NewGuid();
        var writeCount = 0;

        var solutions = new List<Entity>
        {
            new("solution", managedSolId)
            {
                ["uniquename"] = "ManagedSol",
                ["friendlyname"] = "Managed Solution",
                ["ismanaged"] = true,
                ["publisherid"] = new EntityReference("publisher", publisherId)
            },
            new("solution", unmanagedSolId)
            {
                ["uniquename"] = "UnmanagedSol",
                ["friendlyname"] = "Unmanaged Solution",
                ["ismanaged"] = false,
                ["publisherid"] = new EntityReference("publisher", publisherId)
            }
        };

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "report")
                    {
                        var reqId = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "reportid")?.Values.FirstOrDefault() as Guid?;
                        if (reqId == personalReportId)
                        {
                            return new EntityCollection([
                                new Entity("report", personalReportId)
                                {
                                    ["name"] = "MyPersonalReport",
                                    ["filename"] = "Personal.rdl",
                                    ["languagecode"] = 1033,
                                    ["ismanaged"] = false,
                                    ["iscustomizable"] = new BooleanManagedProperty(true),
                                    ["ispersonal"] = true,
                                    ["bodytext"] = "<Report/>"
                                }
                            ]);
                        }
                        return new EntityCollection([
                            new Entity("report", orgReportId)
                            {
                                ["name"] = "OrgReport",
                                ["filename"] = "Org.rdl",
                                ["languagecode"] = 1033,
                                ["ismanaged"] = false,
                                ["iscustomizable"] = new BooleanManagedProperty(true),
                                ["ispersonal"] = false,
                                ["bodytext"] = "<Report/>"
                            }
                        ]);
                    }
                    if (qe.EntityName == "solution")
                        return FilterSolutions(solutions, qe);
                    if (qe.EntityName == "solutioncomponent")
                        return new EntityCollection();
                }
                return new EntityCollection();
            },
            OnRetrieve = (_, _, _) => new Entity("publisher", publisherId)
            {
                ["customizationprefix"] = "dev",
                ["customizationoptionvalueprefix"] = 10000
            },
            OnUpdate = _ => writeCount++,
            OnCreate = _ => { writeCount++; return Guid.NewGuid(); },
            OnDelete = (_, _) => writeCount++,
            OnExecute = req =>
            {
                if (req is AddSolutionComponentRequest) writeCount++;
                return new OrganizationResponse();
            }
        };

        var tool = CreateTool(fake);

        // 1. Managed solution -> blocked with 0 writes (even when description is also provided)
        var managedSolRes = await tool.manage_report(null!, action: "update", report_id: orgReportId.ToString("D"),
            description: "Should not write", solution_name: "ManagedSol");
        Assert.IsTrue(managedSolRes.IsError == true);
        StringAssert.Contains(Text(managedSolRes), "managed");
        Assert.AreEqual(0, writeCount);

        // 2. Non-existent solution -> blocked with 0 writes
        var missingSolRes = await tool.manage_report(null!, action: "update", report_id: orgReportId.ToString("D"),
            description: "Should not write", solution_name: "DoesNotExistSol");
        Assert.IsTrue(missingSolRes.IsError == true);
        Assert.AreEqual(0, writeCount);

        // 3. Personal report -> blocked with 0 writes
        var personalRes = await tool.manage_report(null!, action: "update", report_id: personalReportId.ToString("D"),
            description: "Should not write", solution_name: "UnmanagedSol");
        Assert.IsTrue(personalRes.IsError == true);
        StringAssert.Contains(Text(personalRes), "personal");
        Assert.AreEqual(0, writeCount);

        // 4. Dry-run -> not_executed, 0 writes
        var dryTool = CreateTool(fake, dryRun: true);
        var dryRes = await dryTool.manage_report(null!, action: "update", report_id: orgReportId.ToString("D"),
            description: "Dry run desc", solution_name: "UnmanagedSol");
        Assert.IsFalse(dryRes.IsError == true, Text(dryRes));
        var dryJson = Data(dryRes);
        Assert.AreEqual("not_executed", dryJson.GetProperty("status").GetString());
        Assert.AreEqual("UnmanagedSol", dryJson.GetProperty("solutionName").GetString());
        Assert.IsFalse(dryJson.GetProperty("solutionAdded").GetBoolean());
        Assert.IsFalse(dryJson.GetProperty("alreadyInSolution").GetBoolean());
        Assert.AreEqual(0, writeCount);
    }

    [TestMethod]
    public async Task ManageReport_UpdateWithSolutionName_WhenAddSolutionComponentFails_ReportsPartialStatus()
    {
        var reportId = Guid.NewGuid();
        var solId = Guid.NewGuid();
        var publisherId = Guid.NewGuid();
        var reportUpdates = 0;

        var solutions = new List<Entity>
        {
            new("solution", solId)
            {
                ["uniquename"] = "TargetSol",
                ["friendlyname"] = "Target Solution",
                ["ismanaged"] = false,
                ["publisherid"] = new EntityReference("publisher", publisherId)
            }
        };

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q => q switch
            {
                QueryExpression qe when qe.EntityName == "report" => new EntityCollection([
                    new Entity("report", reportId)
                    {
                        ["name"] = "SalesSummary",
                        ["filename"] = "SalesSummary.rdl",
                        ["languagecode"] = 1033,
                        ["ismanaged"] = false,
                        ["iscustomizable"] = new BooleanManagedProperty(true),
                        ["ispersonal"] = false,
                        ["bodytext"] = "<Report/>"
                    }
                ]),
                QueryExpression qe when qe.EntityName == "solution" => FilterSolutions(solutions, qe),
                QueryExpression qe when qe.EntityName == "solutioncomponent" => new EntityCollection(),
                _ => new EntityCollection()
            },
            OnRetrieve = (_, _, _) => new Entity("publisher", publisherId)
            {
                ["customizationprefix"] = "dev",
                ["customizationoptionvalueprefix"] = 10000
            },
            OnUpdate = _ => reportUpdates++,
            OnExecute = req =>
            {
                if (req is AddSolutionComponentRequest)
                    throw new InvalidOperationException("Privilege prvAppendToSolution denied");
                return new OrganizationResponse();
            }
        };

        var tool = CreateTool(fake);
        var res = await tool.manage_report(null!, action: "update", report_id: reportId.ToString("D"),
            description: "Updated before solution add", solution_name: "TargetSol");

        Assert.AreEqual(1, reportUpdates);
        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(Text(res), "[Partial]");
        StringAssert.Contains(Text(res), "Privilege prvAppendToSolution denied");

        var json = Data(res);
        Assert.AreEqual("partial", json.GetProperty("status").GetString());
        Assert.IsTrue(json.GetProperty("reportUpdated").GetBoolean());
        Assert.IsFalse(json.GetProperty("solutionAdded").GetBoolean());
        Assert.IsFalse(json.GetProperty("alreadyInSolution").GetBoolean());
        Assert.AreEqual("TargetSol", json.GetProperty("solutionName").GetString());
        StringAssert.Contains(json.GetProperty("solutionError").GetString(), "Privilege prvAppendToSolution denied");
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private ManageReportTool CreateTool(FakeSdkClient fake, bool dryRun = false) =>
        new(fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun), new StubConnInfo())
        {
            _envFolder = "dev",
            _workspaceFolder = _root
        };

    private static EntityCollection FilterSolutions(List<Entity> solutions, QueryExpression qe)
    {
        var matches = solutions.Where(s => MatchesFilter(s, qe.Criteria)).ToList();
        return new EntityCollection(matches);
    }

    private static bool MatchesFilter(Entity entity, FilterExpression? filter)
    {
        if (filter == null) return true;
        var results = new List<bool>();
        foreach (var cond in filter.Conditions)
        {
            var actual = entity.Contains(cond.AttributeName) ? entity[cond.AttributeName]?.ToString() ?? "" : "";
            var expected = cond.Values.FirstOrDefault()?.ToString() ?? "";
            var matched = cond.Operator switch
            {
                ConditionOperator.Equal => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
                ConditionOperator.Like => actual.Contains(expected.Trim('%'), StringComparison.OrdinalIgnoreCase),
                _ => true
            };
            results.Add(matched);
        }
        foreach (var child in filter.Filters)
            results.Add(MatchesFilter(entity, child));

        if (results.Count == 0) return true;
        return filter.FilterOperator == LogicalOperator.Or
            ? results.Any(r => r)
            : results.All(r => r);
    }

    private static EntityCollection FilterSolutionComponents(
        List<(Guid SolutionId, Guid ObjectId, int ComponentType)> components,
        QueryExpression qe)
    {
        Guid? solId = null;
        Guid? objId = null;
        int? compType = null;
        foreach (var c in qe.Criteria.Conditions)
        {
            if (c.AttributeName == "solutionid" && c.Values.FirstOrDefault() is Guid s) solId = s;
            if (c.AttributeName == "objectid" && c.Values.FirstOrDefault() is Guid o) objId = o;
            if (c.AttributeName == "componenttype" && c.Values.FirstOrDefault() is int t) compType = t;
        }

        var matched = components
            .Where(x => (!solId.HasValue || x.SolutionId == solId.Value)
                     && (!objId.HasValue || x.ObjectId == objId.Value)
                     && (!compType.HasValue || x.ComponentType == compType.Value))
            .Select(_ => new Entity("solutioncomponent", Guid.NewGuid()))
            .ToList();
        return new EntityCollection(matched);
    }

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static JsonElement Data(CallToolResult r)
    {
        var root = r.StructuredContent!.Value;
        return root.TryGetProperty("details", out var d) ? d : root;
    }

    private sealed class StubConnInfo : IMcpConnectionInfo
    {
        public Uri? ConnectedOrgUri => new("https://org.crm.dynamics.com");
        public string? ConnectedOrgFriendlyName => "Test Org";
        public string? ConnectedOrgUniqueName => "testorg";
        public Version? ConnectedOrgVersion => new(9, 2, 0, 0);
        public Guid TenantId => Guid.Empty;
        public string? EnvironmentId => null;
    }
}
