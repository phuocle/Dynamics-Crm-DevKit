#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class SolutionHistoryAndSettingsTests
{
    private static readonly string[] AllElevenExportFlags =
    [
        "ExportAutoNumberingSettings",
        "ExportCalendarSettings",
        "ExportCustomizationSettings",
        "ExportEmailTrackingSettings",
        "ExportGeneralSettings",
        "ExportMarketingSettings",
        "ExportOutlookSynchronizationSettings",
        "ExportRelationshipRoles",
        "ExportIsvConfig",
        "ExportSales",
        "ExportExternalApplications"
    ];

    // =========================================================================
    // L488.3 / L583.3 — Solution History (msdyn_solutionhistory)
    // =========================================================================

    [TestMethod]
    public async Task History_QueriesMsdynSolutionHistory_NotAsyncOperation_WithFiltersAndPaging()
    {
        using var fake = new FakeSdkClient();
        var queriedEntities = new List<string>();
        var capturedQueries = new List<QueryExpression>();

        var histId1 = Guid.NewGuid();
        var histId2 = Guid.NewGuid();
        var start1 = new DateTime(2026, 3, 10, 10, 0, 0, DateTimeKind.Utc);
        var end1 = new DateTime(2026, 3, 10, 10, 2, 0, DateTimeKind.Utc);

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            queriedEntities.Add(qe.EntityName);
            capturedQueries.Add(qe);

            if (qe.EntityName != "msdyn_solutionhistory")
                return new EntityCollection();

            if (qe.PageInfo.PageNumber == 1)
            {
                var row1 = new Entity("msdyn_solutionhistory", histId1)
                {
                    ["msdyn_name"] = "ContosoCore",
                    ["msdyn_solutionversion"] = "1.2.0.0",
                    ["msdyn_operation"] = new OptionSetValue(0),
                    ["msdyn_suboperation"] = new OptionSetValue(2),
                    ["msdyn_status"] = new OptionSetValue(1),
                    ["msdyn_result"] = false,
                    ["msdyn_starttime"] = start1,
                    ["msdyn_endtime"] = end1,
                    ["msdyn_errorcode"] = "0x80040216",
                    ["msdyn_exceptionmessage"] = "Import failed with client_secret=SuperSecret123",
                    ["msdyn_ismanaged"] = true
                };
                return new EntityCollection([row1])
                {
                    MoreRecords = true,
                    PagingCookie = "<cookie page=\"1\"/>"
                };
            }

            var row2 = new Entity("msdyn_solutionhistory", histId2)
            {
                ["msdyn_name"] = "ContosoCore",
                ["msdyn_solutionversion"] = "1.1.0.0",
                ["msdyn_operation"] = new OptionSetValue(0),
                ["msdyn_status"] = new OptionSetValue(1),
                ["msdyn_result"] = false,
                ["msdyn_starttime"] = start1.AddHours(-1),
                ["msdyn_endtime"] = end1.AddHours(-1)
            };
            return new EntityCollection([row2]) { MoreRecords = false };
        };

        // Page 1 via SolutionHistoryInspector.Inspect
        var page1 = SolutionHistoryInspector.Inspect(
            fake.Client,
            recordId: null,
            maxRecords: 1,
            options: McpPayload.From(new JsonObject
            {
                ["action"] = "history",
                ["solution_name"] = "ContosoCore",
                ["from_date"] = "2026-03-01T00:00:00Z",
                ["to_date"] = "2026-03-31T23:59:59Z",
                ["status"] = "failed",
                ["operation"] = "import"
            }));

        Assert.IsFalse(page1.IsError == true);
        Assert.IsTrue(queriedEntities.All(e => e == "msdyn_solutionhistory"), "Must query msdyn_solutionhistory and never asyncoperation.");
        Assert.AreEqual(1, capturedQueries.Count);

        var q1 = capturedQueries[0];
        Assert.IsTrue(q1.Criteria.Conditions.Any(c => c.AttributeName == "msdyn_name" && Equals(c.Values[0], "ContosoCore")));
        Assert.IsTrue(q1.Criteria.Conditions.Any(c => c.AttributeName == "msdyn_result" && Equals(c.Values[0], false)));
        Assert.IsTrue(q1.Criteria.Conditions.Any(c => c.AttributeName == "msdyn_operation" && Equals(c.Values[0], 0)));
        Assert.IsTrue(q1.Criteria.Conditions.Any(c => c.AttributeName == "msdyn_starttime" && c.Operator == ConditionOperator.GreaterEqual));
        Assert.IsTrue(q1.Criteria.Conditions.Any(c => c.AttributeName == "msdyn_starttime" && c.Operator == ConditionOperator.LessEqual));

        var sc1 = page1.StructuredContent!.Value;
        Assert.AreEqual("msdyn_solutionhistory", sc1.GetProperty("source").GetString());
        Assert.AreEqual(1, sc1.GetProperty("page").GetInt32());
        Assert.IsTrue(sc1.GetProperty("hasMore").GetBoolean());
        var nextCursor = sc1.GetProperty("nextCursor").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(nextCursor));

        var item1 = sc1.GetProperty("items")[0];
        Assert.AreEqual("ContosoCore", item1.GetProperty("solutionName").GetString());
        Assert.AreEqual("1.2.0.0", item1.GetProperty("version").GetString());
        Assert.AreEqual("Import", item1.GetProperty("operation").GetString());
        var exSummary = item1.GetProperty("exceptionSummary").GetString() ?? "";
        Assert.IsFalse(exSummary.Contains("SuperSecret123", StringComparison.Ordinal), "Secret must be redacted in exceptionSummary.");
        Assert.IsTrue(exSummary.Contains("[REDACTED]", StringComparison.Ordinal));

        // Page 2 using nextCursor
        var page2 = SolutionHistoryInspector.Inspect(
            fake.Client,
            recordId: null,
            maxRecords: 1,
            options: McpPayload.From(new JsonObject
            {
                ["action"] = "history",
                ["solution_name"] = "ContosoCore",
                ["status"] = "failed",
                ["operation"] = "import",
                ["cursor"] = nextCursor
            }));

        Assert.IsFalse(page2.IsError == true);
        var sc2 = page2.StructuredContent!.Value;
        Assert.AreEqual(2, sc2.GetProperty("page").GetInt32());
        Assert.IsFalse(sc2.GetProperty("hasMore").GetBoolean());
        Assert.AreEqual(histId2.ToString("D"), sc2.GetProperty("items")[0].GetProperty("solutionHistoryId").GetString());

        // Cursor filter mismatch is rejected
        var badCursor = SolutionHistoryInspector.Inspect(
            fake.Client,
            recordId: null,
            maxRecords: 1,
            options: McpPayload.From(new JsonObject
            {
                ["action"] = "history",
                ["solution_name"] = "OtherSolution",
                ["cursor"] = nextCursor
            }));
        Assert.IsTrue(badCursor.IsError == true);

        // Also routed via SolutionManagement.RunAsync(..., "history", ...)
        var conn = CreateBundle(fake);
        var viaAdmin = await SolutionManagement.RunAsync(
            conn, "history", "ContosoCore",
            McpPayload.From(new JsonObject { ["status"] = "failed", ["max_records"] = 10 }),
            () => Task.FromResult<string?>(null), null, CancellationToken.None);
        Assert.IsFalse(viaAdmin.IsError == true);
        Assert.AreEqual("msdyn_solutionhistory", viaAdmin.StructuredContent!.Value.GetProperty("source").GetString());
        Assert.IsTrue(queriedEntities.All(e => e == "msdyn_solutionhistory"));
    }

    [TestMethod]
    public void History_RejectsInvalidFiltersAndDateRanges()
    {
        using var fake = new FakeSdkClient();

        var badStatus = SolutionHistoryInspector.Inspect(fake.Client, null, 10,
            McpPayload.From(new JsonObject { ["action"] = "history", ["status"] = "bogus" }));
        Assert.IsTrue(badStatus.IsError == true);

        var badOp = SolutionHistoryInspector.Inspect(fake.Client, null, 10,
            McpPayload.From(new JsonObject { ["action"] = "history", ["operation"] = "drop_table" }));
        Assert.IsTrue(badOp.IsError == true);

        var badRange = SolutionHistoryInspector.Inspect(fake.Client, null, 10,
            McpPayload.From(new JsonObject
            {
                ["action"] = "history",
                ["from_date"] = "2026-03-20T00:00:00Z",
                ["to_date"] = "2026-03-10T00:00:00Z"
            }));
        Assert.IsTrue(badRange.IsError == true);

        var badPage = SolutionHistoryInspector.Inspect(fake.Client, null, 10,
            McpPayload.From(new JsonObject { ["action"] = "history", ["page"] = 0 }));
        Assert.IsTrue(badPage.IsError == true);
    }

    // =========================================================================
    // L488.2 — Import Job Log (importjob + asyncoperation correlation)
    // =========================================================================

    [TestMethod]
    public async Task ImportLog_MockExample_J1AndA1_SingleColumnError_SeparatesAsyncStatus()
    {
        using var fake = new FakeSdkClient();
        var j1 = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var queriedEntities = new List<string>();

        const string importXml = """
            <importexportxml>
              <entities>
                <entity name="account" localizedname="Account">
                  <attributes>
                    <attribute name="new_contractcode" localizedname="Contract Code">
                      <result result="failure" errorcode="0x80040216" errortext="Cannot change attribute type for new_contractcode." />
                    </attribute>
                  </attributes>
                </entity>
              </entities>
            </importexportxml>
            """;

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            queriedEntities.Add(qe.EntityName);
            if (qe.EntityName == "importjob")
            {
                return new EntityCollection([
                    new Entity("importjob", j1)
                    {
                        ["name"] = "ContosoCore Import",
                        ["solutionname"] = "ContosoCore",
                        ["progress"] = 100.0,
                        ["startedon"] = new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc),
                        ["completedon"] = new DateTime(2026, 3, 15, 8, 1, 0, DateTimeKind.Utc),
                        ["data"] = importXml
                    }
                ]);
            }
            if (qe.EntityName == "asyncoperation")
            {
                return new EntityCollection([
                    new Entity("asyncoperation", a1)
                    {
                        ["name"] = "Import Solution Async",
                        ["statecode"] = new OptionSetValue(3),
                        ["statuscode"] = new OptionSetValue(31),
                        ["friendlymessage"] = "Solution import failed during attribute update."
                    }
                ]);
            }
            return new EntityCollection();
        };

        // Call with J1 and A1 (A1 has no explicit correlationid == J1 -> idConfirmed = false)
        var res = SolutionHistoryInspector.Inspect(
            fake.Client,
            recordId: null,
            maxRecords: null,
            options: McpPayload.From(new JsonObject
            {
                ["action"] = "import_log",
                ["import_job_id"] = j1.ToString("D"),
                ["async_operation_id"] = a1.ToString("D")
            }));

        Assert.IsFalse(res.IsError == true);
        CollectionAssert.Contains(queriedEntities, "importjob");
        CollectionAssert.Contains(queriedEntities, "asyncoperation");

        var sc = res.StructuredContent!.Value;
        Assert.AreEqual("importjob", sc.GetProperty("source").GetString());
        Assert.AreEqual(j1.ToString("D"), sc.GetProperty("importJobId").GetString());
        Assert.AreEqual("failed", sc.GetProperty("jobState").GetString());
        Assert.IsTrue(sc.GetProperty("isFailed").GetBoolean());
        Assert.IsFalse(sc.GetProperty("isFallbackId").GetBoolean());
        Assert.IsFalse(sc.GetProperty("idConfirmed").GetBoolean(), "Unlinked A1 must be marked idConfirmed=false.");
        Assert.AreEqual(1, sc.GetProperty("errorCount").GetInt32());

        var compErr = sc.GetProperty("componentErrors")[0];
        Assert.AreEqual("new_contractcode", compErr.GetProperty("columnName").GetString());
        Assert.AreEqual("account", compErr.GetProperty("entityName").GetString());
        Assert.AreEqual("0x80040216", compErr.GetProperty("errorCode").GetString());

        var asyncOp = sc.GetProperty("asyncOperation");
        Assert.AreEqual(a1.ToString("D"), asyncOp.GetProperty("asyncOperationId").GetString());
        Assert.AreEqual("Failed", asyncOp.GetProperty("status").GetString());
        Assert.AreEqual(31, asyncOp.GetProperty("statusCode").GetInt32());

        // Also routed cleanly via SolutionManagement.RunAsync
        var conn = CreateBundle(fake);
        var viaAdmin = await SolutionManagement.RunAsync(
            conn, "import_log", j1.ToString("D"),
            McpPayload.From(new JsonObject { ["async_operation_id"] = a1.ToString("D") }),
            () => Task.FromResult<string?>(null), null, CancellationToken.None);
        Assert.IsFalse(viaAdmin.IsError == true);
        Assert.AreEqual("new_contractcode", viaAdmin.StructuredContent!.Value.GetProperty("componentErrors")[0].GetProperty("columnName").GetString());
    }

    [TestMethod]
    public void ImportLog_DistinguishesRunningFailedAndEmptyLog_AndFallbackId()
    {
        using var fake = new FakeSdkClient();
        var runningId = Guid.NewGuid();
        var emptyId = Guid.NewGuid();
        var fallbackAsyncId = Guid.NewGuid();

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            var filterGuid = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault() as Guid?;
            if (qe.EntityName == "importjob")
            {
                if (filterGuid == runningId)
                {
                    return new EntityCollection([
                        new Entity("importjob", runningId)
                        {
                            ["solutionname"] = "ContosoCore",
                            ["progress"] = 42.5,
                            ["startedon"] = DateTime.UtcNow.AddMinutes(-2),
                            ["data"] = "<importexportxml><entities><entity name=\"account\"/></entities></importexportxml>"
                        }
                    ]);
                }
                if (filterGuid == emptyId)
                {
                    return new EntityCollection([
                        new Entity("importjob", emptyId)
                        {
                            ["solutionname"] = "ContosoCore",
                            ["progress"] = 100.0,
                            ["startedon"] = DateTime.UtcNow.AddMinutes(-5),
                            ["completedon"] = DateTime.UtcNow.AddMinutes(-4),
                            ["data"] = ""
                        }
                    ]);
                }
                return new EntityCollection();
            }
            if (qe.EntityName == "asyncoperation" && filterGuid == fallbackAsyncId)
            {
                return new EntityCollection([
                    new Entity("asyncoperation", fallbackAsyncId)
                    {
                        ["name"] = "ImportSolutionAsync",
                        ["statecode"] = new OptionSetValue(0),
                        ["statuscode"] = new OptionSetValue(20)
                    }
                ]);
            }
            return new EntityCollection();
        };

        // Running job
        var runningRes = SolutionHistoryInspector.Inspect(fake.Client, runningId.ToString("D"), null, McpPayload.From(null));
        Assert.IsFalse(runningRes.IsError == true);
        var rSc = runningRes.StructuredContent!.Value;
        Assert.AreEqual("running", rSc.GetProperty("jobState").GetString());
        Assert.IsTrue(rSc.GetProperty("isRunning").GetBoolean());
        Assert.IsFalse(rSc.GetProperty("isFailed").GetBoolean());
        Assert.IsFalse(rSc.GetProperty("isEmptyLog").GetBoolean());

        // Empty log
        var emptyRes = SolutionHistoryInspector.Inspect(fake.Client, emptyId.ToString("D"), null, McpPayload.From(null));
        Assert.IsFalse(emptyRes.IsError == true);
        var eSc = emptyRes.StructuredContent!.Value;
        Assert.AreEqual("empty_log", eSc.GetProperty("jobState").GetString());
        Assert.IsTrue(eSc.GetProperty("isEmptyLog").GetBoolean());
        Assert.IsFalse(eSc.GetProperty("isRunning").GetBoolean());
        Assert.IsFalse(eSc.GetProperty("isFailed").GetBoolean());

        // Fallback ID (asyncOperationId supplied where importJobId expected)
        var fallbackRes = SolutionHistoryInspector.Inspect(fake.Client, fallbackAsyncId.ToString("D"), null, McpPayload.From(null));
        Assert.IsFalse(fallbackRes.IsError == true);
        var fSc = fallbackRes.StructuredContent!.Value;
        Assert.AreEqual("asyncoperation_fallback", fSc.GetProperty("source").GetString());
        Assert.IsFalse(fSc.GetProperty("importJobFound").GetBoolean());
        Assert.IsTrue(fSc.GetProperty("isFallbackId").GetBoolean());
        Assert.IsFalse(fSc.GetProperty("idConfirmed").GetBoolean());
        Assert.AreEqual("In Progress", fSc.GetProperty("asyncOperation").GetProperty("status").GetString());
    }

    // =========================================================================
    // L488.1 — validate_settings, import with ComponentParameters, Export*Settings
    // =========================================================================

    [TestMethod]
    public async Task ValidateSettings_ValidAndInvalid_RedactsSecrets_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        fake.OnExecute = req => { executed.Add(req); return new OrganizationResponse(); };
        var conn = CreateBundle(fake);

        var tempDir = Path.Combine(Path.GetTempPath(), $"devkit-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string secretVal = "TopSecretApiKey987654";
            const string connStrSecret = "Server=db;Password=MyDbPass!;User=sa;";
            var validSettingsJson = new JsonObject
            {
                ["EnvironmentVariables"] = new JsonArray
                {
                    new JsonObject { ["SchemaName"] = "cnt_ApiEndpoint", ["Value"] = "https://api.contoso.example" },
                    new JsonObject { ["SchemaName"] = "cnt_ApiSecretKey", ["Value"] = secretVal },
                    new JsonObject { ["SchemaName"] = "cnt_DbConfig", ["Value"] = connStrSecret }
                },
                ["ConnectionReferences"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["LogicalName"] = "cnt_sharedcommondataserviceforapps_12345",
                        ["ConnectionId"] = "conn-guid-1",
                        ["ConnectorId"] = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps"
                    }
                }
            };

            // 1. Validate via settings_json
            var resJson = await SolutionManagement.RunAsync(
                conn, "validate_settings", null,
                McpPayload.From(new JsonObject { ["settings_json"] = validSettingsJson }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);

            Assert.IsFalse(resJson.IsError == true);
            Assert.AreEqual(0, executed.Count, "validate_settings must perform 0 writes.");
            var serialized = resJson.StructuredContent!.Value.GetRawText();
            Assert.IsFalse(serialized.Contains(secretVal, StringComparison.Ordinal), "Secret value must never leak.");
            Assert.IsFalse(serialized.Contains("MyDbPass!", StringComparison.Ordinal), "Password in connection string must never leak.");
            Assert.AreEqual(2, resJson.StructuredContent!.Value.GetProperty("redactedCount").GetInt32());
            Assert.AreEqual(3, resJson.StructuredContent!.Value.GetProperty("environmentVariableCount").GetInt32());
            Assert.AreEqual(1, resJson.StructuredContent!.Value.GetProperty("connectionReferenceCount").GetInt32());

            // 2. Validate via settings_file inside workspace
            var settingsPath = Path.Combine(tempDir, "deployment-settings.json");
            await File.WriteAllTextAsync(settingsPath, validSettingsJson.ToJsonString());
            var resFile = await SolutionManagement.RunAsync(
                conn, "validate_settings", null,
                McpPayload.From(new JsonObject { ["settings_file"] = "deployment-settings.json" }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsFalse(resFile.IsError == true);
            Assert.AreEqual("settings_file", resFile.StructuredContent!.Value.GetProperty("source").GetString());

            // 3. Reject malformed JSON
            var badJson = await SolutionManagement.RunAsync(
                conn, "validate_settings", null,
                McpPayload.From(new JsonObject { ["settings_json"] = "{ invalid json" }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsTrue(badJson.IsError == true);

            // 4. Reject unknown top-level key
            var unknownKey = await SolutionManagement.RunAsync(
                conn, "validate_settings", null,
                McpPayload.From(new JsonObject { ["settings_json"] = new JsonObject { ["UnknownSection"] = new JsonArray() } }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsTrue(unknownKey.IsError == true);

            // 5. Reject missing SchemaName, missing ConnectorId, duplicate SchemaName
            var missingFields = await SolutionManagement.RunAsync(
                conn, "validate_settings", null,
                McpPayload.From(new JsonObject
                {
                    ["settings_json"] = new JsonObject
                    {
                        ["EnvironmentVariables"] = new JsonArray
                        {
                            new JsonObject { ["SchemaName"] = "cnt_Dup", ["Value"] = "1" },
                            new JsonObject { ["SchemaName"] = "cnt_Dup", ["Value"] = "2" },
                            new JsonObject { ["Value"] = "missing_schema" }
                        },
                        ["ConnectionReferences"] = new JsonArray
                        {
                            new JsonObject { ["LogicalName"] = "cnt_conn", ["ConnectionId"] = "c1" }
                        }
                    }
                }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsTrue(missingFields.IsError == true);

            // 6. Reject settings_file outside workspace
            var outsideFile = await SolutionManagement.RunAsync(
                conn, "validate_settings", null,
                McpPayload.From(new JsonObject { ["settings_file"] = "..\\outside.json" }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsTrue(outsideFile.IsError == true);

            Assert.AreEqual(0, executed.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public async Task Import_BlocksInvalidSettings_MapsValidSettingsToComponentParameters_AndRedactsDryRun()
    {
        using var fake = new FakeSdkClient();
        var executedImports = new List<OrganizationRequest>();

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            executedImports.Add(req);
            return new OrganizationResponse();
        };

        var tempDir = Path.Combine(Path.GetTempPath(), $"devkit-import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var zipPath = CreateMinimalSolutionZip(tempDir, "ContosoApp", "1.0.0.0", isManaged: false);
            var conn = CreateBundle(fake);

            // 1. Invalid settings JSON blocks import BEFORE ImportSolutionRequest (0 writes)
            var badImport = await SolutionManagement.RunAsync(
                conn, "import", null,
                McpPayload.From(new JsonObject
                {
                    ["file_path"] = zipPath,
                    ["settings_json"] = "{ not valid json"
                }),
                () => Task.FromResult<string?>(tempDir),
                AcceptImportConfirmation(),
                CancellationToken.None);
            Assert.IsTrue(badImport.IsError == true);
            Assert.AreEqual(0, executedImports.Count, "Invalid settings must block import with 0 writes.");

            const string secretToken = "SecretTokenValue_XYZ";
            var validSettings = new JsonObject
            {
                ["EnvironmentVariables"] = new JsonArray
                {
                    new JsonObject { ["SchemaName"] = "cnt_ServiceUrl", ["Value"] = "https://svc.example" },
                    new JsonObject { ["SchemaName"] = "cnt_AuthToken", ["Value"] = secretToken }
                },
                ["ConnectionReferences"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["LogicalName"] = "cnt_dataverse_ref",
                        ["ConnectionId"] = "conn-123",
                        ["ConnectorId"] = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps"
                    }
                }
            };

            // 2. Dry-run with valid settings: 0 writes and secret redacted in preview
            var dryConn = CreateBundle(fake, dryRun: true);
            var dryRes = await SolutionManagement.RunAsync(
                dryConn, "import", null,
                McpPayload.From(new JsonObject
                {
                    ["file_path"] = zipPath,
                    ["settings_json"] = validSettings.DeepClone()
                }),
                () => Task.FromResult<string?>(tempDir),
                null,
                CancellationToken.None);
            Assert.IsFalse(dryRes.IsError == true);
            Assert.AreEqual("not_executed", dryRes.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(0, executedImports.Count);
            Assert.IsFalse(dryRes.StructuredContent!.Value.GetRawText().Contains(secretToken, StringComparison.Ordinal));

            // 3. Declined confirmation: 0 writes
            var declinedRes = await SolutionManagement.RunAsync(
                conn, "import", null,
                McpPayload.From(new JsonObject
                {
                    ["file_path"] = zipPath,
                    ["settings_json"] = validSettings.DeepClone()
                }),
                () => Task.FromResult<string?>(tempDir),
                (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }),
                CancellationToken.None);
            Assert.IsFalse(declinedRes.IsError == true);
            Assert.AreEqual(0, executedImports.Count);

            // 4. Confirmed import with valid settings maps to ImportSolutionRequest.ComponentParameters
            var okRes = await SolutionManagement.RunAsync(
                conn, "import", null,
                McpPayload.From(new JsonObject
                {
                    ["file_path"] = zipPath,
                    ["settings_json"] = validSettings.DeepClone()
                }),
                () => Task.FromResult<string?>(tempDir),
                AcceptImportConfirmation(),
                CancellationToken.None);

            Assert.IsFalse(okRes.IsError == true);
            Assert.AreEqual("imported", okRes.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsFalse(okRes.StructuredContent!.Value.GetRawText().Contains(secretToken, StringComparison.Ordinal));
            Assert.AreEqual(1, executedImports.Count);

            var importReq = executedImports[0] as ImportSolutionRequest;
            Assert.IsNotNull(importReq);
            Assert.IsNotNull(importReq.ComponentParameters);
            Assert.AreEqual(3, importReq.ComponentParameters.Entities.Count);

            var envEntities = importReq.ComponentParameters.Entities.Where(e => e.LogicalName == "environmentvariablevalue").ToList();
            Assert.AreEqual(2, envEntities.Count);
            Assert.IsTrue(envEntities.Any(e => Equals(e["schemaname"], "cnt_ServiceUrl") && Equals(e["value"], "https://svc.example")));
            Assert.IsTrue(envEntities.Any(e => Equals(e["schemaname"], "cnt_AuthToken") && Equals(e["value"], secretToken)));

            var connEntities = importReq.ComponentParameters.Entities.Where(e => e.LogicalName == "connectionreference").ToList();
            Assert.AreEqual(1, connEntities.Count);
            Assert.AreEqual("cnt_dataverse_ref", connEntities[0]["connectionreferencelogicalname"]);
            Assert.AreEqual("conn-123", connEntities[0]["connectionid"]);
            Assert.AreEqual("/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps", connEntities[0]["connectorid"]);

            // 5. Import without settings leaves ComponentParameters null (existing behavior preserved)
            var noSettingsRes = await SolutionManagement.RunAsync(
                conn, "import", null,
                McpPayload.From(new JsonObject { ["file_path"] = zipPath }),
                () => Task.FromResult<string?>(tempDir),
                AcceptImportConfirmation(),
                CancellationToken.None);
            Assert.IsFalse(noSettingsRes.IsError == true);
            Assert.AreEqual(2, executedImports.Count);
            var reqNoSettings = (ImportSolutionRequest)executedImports[1];
            Assert.IsFalse(reqNoSettings.Parameters.Contains("ComponentParameters"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public async Task Export_ThreeStateAllElevenFlags_OmittedTrueFalse_AndRejectsUnknownFlags()
    {
        using var fake = new FakeSdkClient();
        var exportRequests = new List<ExportSolutionRequest>();
        var sol = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "ContosoExport",
            ["friendlyname"] = "Contoso Export",
            ["version"] = "1.0.0.0",
            ["ismanaged"] = false
        };

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName == "solution" ? new EntityCollection([sol]) : new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is ExportSolutionRequest er)
            {
                exportRequests.Add(er);
                return new ExportSolutionResponse { Results = { ["ExportSolutionFile"] = new byte[] { 0x50, 0x4B, 0x05, 0x06 } } };
            }
            return new OrganizationResponse();
        };

        var conn = CreateBundle(fake);
        var tempDir = Path.Combine(Path.GetTempPath(), $"devkit-export-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // State 1: Omitted export_settings -> NONE of the 11 Export* keys are set on ExportSolutionRequest
            var resOmitted = await SolutionManagement.RunAsync(
                conn, "export", "ContosoExport",
                McpPayload.From(new JsonObject { ["managed"] = false }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsFalse(resOmitted.IsError == true);
            Assert.AreEqual(1, exportRequests.Count);
            foreach (var flag in AllElevenExportFlags)
                Assert.IsFalse(exportRequests[0].Parameters.Contains(flag), $"Omitted flag '{flag}' must NOT be assigned on ExportSolutionRequest.");

            // State 2: All 11 flags explicitly true (mix of PascalCase and snake_case)
            var allTrueObj = new JsonObject
            {
                ["ExportAutoNumberingSettings"] = true,
                ["export_calendar_settings"] = true,
                ["ExportCustomizationSettings"] = true,
                ["export_email_tracking_settings"] = true,
                ["ExportGeneralSettings"] = true,
                ["export_marketing_settings"] = true,
                ["ExportOutlookSynchronizationSettings"] = true,
                ["export_relationship_roles"] = true,
                ["ExportIsvConfig"] = true,
                ["export_sales"] = true,
                ["ExportExternalApplications"] = true
            };
            var resTrue = await SolutionManagement.RunAsync(
                conn, "export", "ContosoExport",
                McpPayload.From(new JsonObject { ["managed"] = true, ["export_settings"] = allTrueObj }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsFalse(resTrue.IsError == true);
            Assert.AreEqual(2, exportRequests.Count);
            foreach (var flag in AllElevenExportFlags)
            {
                Assert.IsTrue(exportRequests[1].Parameters.Contains(flag), $"Flag '{flag}' must be present when set to true.");
                Assert.AreEqual(true, exportRequests[1].Parameters[flag]);
            }

            // State 3: All 11 flags explicitly false
            var allFalseObj = new JsonObject();
            foreach (var flag in AllElevenExportFlags)
                allFalseObj[flag] = false;
            var resFalse = await SolutionManagement.RunAsync(
                conn, "export", "ContosoExport",
                McpPayload.From(new JsonObject { ["managed"] = false, ["export_settings"] = allFalseObj }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsFalse(resFalse.IsError == true);
            Assert.AreEqual(3, exportRequests.Count);
            foreach (var flag in AllElevenExportFlags)
            {
                Assert.IsTrue(exportRequests[2].Parameters.Contains(flag), $"Flag '{flag}' must be present when explicitly set to false.");
                Assert.AreEqual(false, exportRequests[2].Parameters[flag]);
            }

            // Partial state: only 2 flags specified -> other 9 must remain omitted
            var partialObj = new JsonObject
            {
                ["ExportSales"] = true,
                ["ExportIsvConfig"] = false
            };
            var resPartial = await SolutionManagement.RunAsync(
                conn, "export", "ContosoExport",
                McpPayload.From(new JsonObject { ["export_settings"] = partialObj }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsFalse(resPartial.IsError == true);
            Assert.AreEqual(4, exportRequests.Count);
            Assert.AreEqual(true, exportRequests[3].Parameters["ExportSales"]);
            Assert.AreEqual(false, exportRequests[3].Parameters["ExportIsvConfig"]);
            foreach (var flag in AllElevenExportFlags.Where(f => f is not ("ExportSales" or "ExportIsvConfig")))
                Assert.IsFalse(exportRequests[3].Parameters.Contains(flag), $"Unmentioned flag '{flag}' must remain omitted.");

            // Reject missing 'Export' prefix and unknown keys (0 additional executions)
            var badPrefix = await SolutionManagement.RunAsync(
                conn, "export", "ContosoExport",
                McpPayload.From(new JsonObject { ["export_settings"] = new JsonObject { ["AutoNumberingSettings"] = true } }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsTrue(badPrefix.IsError == true);

            var unknownFlag = await SolutionManagement.RunAsync(
                conn, "export", "ContosoExport",
                McpPayload.From(new JsonObject { ["export_settings"] = new JsonObject { ["ExportBogusSetting"] = true } }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsTrue(unknownFlag.IsError == true);

            Assert.AreEqual(4, exportRequests.Count, "Invalid export_settings must not execute ExportSolutionRequest.");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static string CreateMinimalSolutionZip(string dir, string uniqueName, string version, bool isManaged)
    {
        var zipPath = Path.Combine(dir, $"{uniqueName}.zip");
        using var fs = File.Create(zipPath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("solution.xml");
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write($"""
            <ImportExportXml>
              <SolutionManifest>
                <UniqueName>{uniqueName}</UniqueName>
                <LocalizedNames><LocalizedName description="{uniqueName}" languagecode="1033" /></LocalizedNames>
                <Version>{version}</Version>
                <Managed>{(isManaged ? "1" : "0")}</Managed>
                <Publisher><UniqueName>ContosoPub</UniqueName></Publisher>
              </SolutionManifest>
            </ImportExportXml>
            """);
        return zipPath;
    }

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptImportConfirmation() =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                ["confirm_solution_import"] = JsonDocument.Parse("true").RootElement
            }
        });

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://wu01-test.example.invalid");
        public string ConnectedOrgFriendlyName => "WU01 Test";
        public string ConnectedOrgUniqueName => "wu01test";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}
