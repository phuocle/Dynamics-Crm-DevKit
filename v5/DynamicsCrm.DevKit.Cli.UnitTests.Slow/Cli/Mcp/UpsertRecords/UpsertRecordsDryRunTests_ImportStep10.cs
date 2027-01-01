#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.UpsertRecords;

/// <summary>
/// Unit tests for Batch 10 — DEVKIT-IMPORT-001:
/// <list type="bullet">
///   <item>L579.1: <c>importmap</c> CRUD (<c>list_maps</c>, <c>detail_map</c>, <c>create_map</c>, <c>update_map</c>, <c>delete_map</c>, <c>replace_mappings</c>), pre-submit <c>validate</c>, <c>submit</c> (<c>import</c> + <c>importfile</c> + <c>ParseImportRequest</c> -&gt; <c>TransformImportRequest</c> -&gt; <c>ImportRecordsImportRequest</c>), read-only <c>status</c>, and <c>inspect_diagnostics / import_log</c> (<see cref="ImportLogInspector"/>).</item>
///   <item>L579.2: Dataflow separation (<c>list_dataflows</c>, <c>detail_dataflow</c>, and explicit <c>status="unsupported"</c> write-block on <c>create_dataflow</c>/<c>update_dataflow</c>/<c>refresh_dataflow</c>).</item>
/// </list>
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class UpsertRecordsDryRunTests_ImportStep10
{
    // ── L579.1: importmap & columnmapping CRUD ──────────────────────────────

    [TestMethod]
    public async Task ImportMap_ListAndDetail_ReadOnly_ReturnsMapsAndColumnMappingsWithZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var mapId = Guid.NewGuid();
        var cmId = Guid.NewGuid();

        probe.ImportMaps[mapId] = MakeImportMap(mapId, "Account CSV Map");
        probe.ColumnMappings[cmId] = MakeColumnMapping(cmId, mapId, "account", "Name", "account", "name");

        var listResult = await ImportOperations.RunAsync(
            probe.Connection, "list_maps", null, null, Payload("""{ "name_filter": "Account" }"""), UnexpectedConfirmation);

        Assert.IsFalse(listResult.IsError == true, Text(listResult));
        Assert.AreEqual(0, probe.TotalWriteCalls);
        var listData = Structured(listResult);
        Assert.AreEqual(1, listData.GetProperty("count").GetInt32());
        Assert.IsFalse(listData.GetProperty("columnMappingUpdateSupported").GetBoolean());
        Assert.AreEqual(0, listData.GetProperty("writesPerformed").GetInt32());

        var detailResult = await ImportOperations.RunAsync(
            probe.Connection, "detail_map", null, mapId.ToString("D"), Payload("{}"), UnexpectedConfirmation);

        Assert.IsFalse(detailResult.IsError == true, Text(detailResult));
        Assert.AreEqual(0, probe.TotalWriteCalls);
        var detailData = Structured(detailResult);
        Assert.AreEqual(1, detailData.GetProperty("columnMappingCount").GetInt32());
        Assert.IsFalse(detailData.GetProperty("columnMappingUpdateSupported").GetBoolean());
        Assert.AreEqual("name", detailData.GetProperty("columnMappings")[0].GetProperty("targetAttributeName").GetString());
    }

    [TestMethod]
    public async Task ImportMap_CreateMap_DryRun_ReturnsPreviewWithZeroWrites()
    {
        using var probe = new ImportTestProbe(dryRun: true);
        var payload = Payload("""
        {
          "name": "Accounts Standard Map",
          "description": "Maps account CSV",
          "mappings": [
            { "source_attribute_name": "Account Name", "target_entity_name": "account", "target_attribute_name": "name" }
          ]
        }
        """);

        var result = await ImportOperations.RunAsync(
            probe.Connection, "create_map", "account", null, payload, UnexpectedConfirmation);

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[DryRun] ");
        Assert.AreEqual(0, probe.TotalWriteCalls);

        var data = Structured(result);
        Assert.IsTrue(data.GetProperty("dryRun").GetBoolean());
        Assert.IsFalse(data.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("writesPerformed").GetInt32());
    }

    [TestMethod]
    public async Task ImportMap_CreateMap_Accepted_CreatesImportMapAndColumnMappings()
    {
        using var probe = new ImportTestProbe();
        var payload = Payload("""
        {
          "name": "Accounts Standard Map",
          "mappings": [
            { "source_attribute_name": "Account Name", "target_entity_name": "account", "target_attribute_name": "name" },
            { "source_attribute_name": "Employees", "target_entity_name": "account", "target_attribute_name": "numberofemployees" }
          ]
        }
        """);

        var result = await ImportOperations.RunAsync(
            probe.Connection, "create_map", "account", null, payload, AcceptConfirmation("confirmImportMapCreate"));

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.HasCount(1, probe.CreatedEntities.Where(e => e.LogicalName == "importmap").ToList());
        Assert.HasCount(2, probe.CreatedEntities.Where(e => e.LogicalName == "columnmapping").ToList());
        Assert.AreEqual(0, probe.UpdatedEntities.Count);

        var data = Structured(result);
        Assert.AreEqual(3, data.GetProperty("writesPerformed").GetInt32());
        Assert.AreEqual(2, data.GetProperty("columnMappingIds").GetArrayLength());
    }

    [TestMethod]
    public async Task ImportMap_UpdateMap_WithMappingsPayload_RejectedBecauseColumnMappingHasNoUpdate()
    {
        using var probe = new ImportTestProbe();
        var mapId = Guid.NewGuid();
        probe.ImportMaps[mapId] = MakeImportMap(mapId, "Existing Map");

        var payload = Payload("""
        {
          "name": "Renamed Map",
          "mappings": [
            { "source_attribute_name": "Name", "target_entity_name": "account", "target_attribute_name": "name" }
          ]
        }
        """);

        var result = await ImportOperations.RunAsync(
            probe.Connection, "update_map", null, mapId.ToString("D"), payload, UnexpectedConfirmation);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "columnmapping");
        StringAssert.Contains(Text(result), "replace_mappings");
        Assert.AreEqual(0, probe.TotalWriteCalls);
        Assert.AreEqual(0, probe.UpdatedEntities.Count);
    }

    [TestMethod]
    public async Task ImportMap_UpdateMap_MetadataOnly_UpdatesImportMapAndNeverColumnMapping()
    {
        using var probe = new ImportTestProbe();
        var mapId = Guid.NewGuid();
        probe.ImportMaps[mapId] = MakeImportMap(mapId, "Old Name");

        var result = await ImportOperations.RunAsync(
            probe.Connection, "update_map", null, mapId.ToString("D"),
            Payload("""{ "name": "New Name", "description": "Updated" }"""),
            AcceptConfirmation("confirmImportMapUpdate"));

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.HasCount(1, probe.UpdatedEntities);
        Assert.AreEqual("importmap", probe.UpdatedEntities[0].LogicalName);
        Assert.AreEqual(0, probe.UpdatedEntities.Count(e => e.LogicalName == "columnmapping"));
    }

    [TestMethod]
    public async Task ImportMap_DeleteMap_DeclinedConfirmation_ZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var mapId = Guid.NewGuid();
        probe.ImportMaps[mapId] = MakeImportMap(mapId, "Map To Keep");

        var result = await ImportOperations.RunAsync(
            probe.Connection, "delete_map", null, mapId.ToString("D"), Payload("{}"), DeclineConfirmation());

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Blocked] ");
        Assert.AreEqual(0, probe.TotalWriteCalls);
    }

    [TestMethod]
    public async Task ImportMap_ReplaceMappings_DryRun_PreviewsDeleteAndCreateWithZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var mapId = Guid.NewGuid();
        var oldCmId = Guid.NewGuid();
        probe.ImportMaps[mapId] = MakeImportMap(mapId, "Account Map");
        probe.ColumnMappings[oldCmId] = MakeColumnMapping(oldCmId, mapId, "account", "OldCol", "account", "name");

        var payload = Payload("""
        {
          "dry_run": true,
          "mappings": [
            { "source_attribute_name": "NewCol", "target_entity_name": "account", "target_attribute_name": "name" }
          ]
        }
        """);

        var result = await ImportOperations.RunAsync(
            probe.Connection, "replace_mappings", "account", mapId.ToString("D"), payload, UnexpectedConfirmation);

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[DryRun] ");
        Assert.AreEqual(0, probe.TotalWriteCalls);

        var data = Structured(result);
        Assert.AreEqual(0, data.GetProperty("updateCallsPlanned").GetInt32());
        Assert.IsFalse(data.GetProperty("columnMappingUpdateSupported").GetBoolean());
        Assert.AreEqual(1, data.GetProperty("toDelete").GetArrayLength());
        Assert.AreEqual(1, data.GetProperty("toCreate").GetArrayLength());
    }

    [TestMethod]
    public async Task ImportMap_ReplaceMappings_Accepted_DeletesOldAndCreatesNew_NeverCallsUpdateOnColumnMapping()
    {
        using var probe = new ImportTestProbe();
        var mapId = Guid.NewGuid();
        var oldCm1 = Guid.NewGuid();
        var oldCm2 = Guid.NewGuid();
        probe.ImportMaps[mapId] = MakeImportMap(mapId, "Account Map");
        probe.ColumnMappings[oldCm1] = MakeColumnMapping(oldCm1, mapId, "account", "OldName", "account", "name");
        probe.ColumnMappings[oldCm2] = MakeColumnMapping(oldCm2, mapId, "account", "OldPhone", "account", "telephone1");

        var payload = Payload("""
        {
          "mappings": [
            { "source_attribute_name": "AccountName", "target_entity_name": "account", "target_attribute_name": "name" }
          ]
        }
        """);

        var result = await ImportOperations.RunAsync(
            probe.Connection, "replace_mappings", "account", mapId.ToString("D"),
            payload, AcceptConfirmation("confirmReplaceColumnMappings"));

        Assert.IsFalse(result.IsError == true, Text(result));

        // CRITICAL DEVKITV4 PROOF: Update is NEVER called on columnmapping!
        Assert.AreEqual(0, probe.UpdatedEntities.Count);
        Assert.AreEqual(0, probe.ExecutedRequests.OfType<UpdateRequest>().Count());

        var deletedColumnMappings = probe.DeletedEntities.Where(d => d.LogicalName == "columnmapping").Select(d => d.Id).ToArray();
        Assert.HasCount(2, deletedColumnMappings);
        CollectionAssert.Contains(deletedColumnMappings, oldCm1);
        CollectionAssert.Contains(deletedColumnMappings, oldCm2);

        var createdColumnMappings = probe.CreatedEntities.Where(e => e.LogicalName == "columnmapping").ToArray();
        Assert.HasCount(1, createdColumnMappings);
        Assert.AreEqual("AccountName", createdColumnMappings[0]["sourceattributename"]);
        Assert.AreEqual("name", createdColumnMappings[0]["targetattributename"]);

        var data = Structured(result);
        Assert.AreEqual(2, data.GetProperty("deletedCount").GetInt32());
        Assert.AreEqual(1, data.GetProperty("createdCount").GetInt32());
        Assert.AreEqual(0, data.GetProperty("updateCallsPerformed").GetInt32());
    }

    // ── L579.1: validate (0 writes) ─────────────────────────────────────────

    [TestMethod]
    public async Task Validate_ValidCsvWithImportMap_ReturnsValidWithZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var mapId = Guid.NewGuid();
        probe.ImportMaps[mapId] = MakeImportMap(mapId, "Account Map");
        probe.ColumnMappings[Guid.NewGuid()] = MakeColumnMapping(Guid.NewGuid(), mapId, "account", "Company", "account", "name");
        probe.ColumnMappings[Guid.NewGuid()] = MakeColumnMapping(Guid.NewGuid(), mapId, "account", "Employees", "account", "numberofemployees");

        var csv = "Company,Employees\nContoso,120\nFabrikam,45\nAdventure Works,300";
        var payload = Payload(JsonSerializer.Serialize(new
        {
            import_map_id = mapId.ToString("D"),
            csv_content = csv
        }));

        var result = await ImportOperations.RunAsync(
            probe.Connection, "validate", "account", null, payload, UnexpectedConfirmation);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, probe.TotalWriteCalls);

        var data = Structured(result);
        Assert.IsTrue(data.GetProperty("valid").GetBoolean());
        Assert.IsTrue(data.GetProperty("canSubmit").GetBoolean());
        Assert.AreEqual(3, data.GetProperty("dataRowCount").GetInt32());
        Assert.AreEqual(0, data.GetProperty("issueCount").GetInt32());
        Assert.AreEqual(0, data.GetProperty("writesPerformed").GetInt32());
    }

    [TestMethod]
    public async Task Validate_MissingRequiredColumnAndTypeMismatchOnLine2_ReportsExactLineAndZeroWrites()
    {
        using var probe = new ImportTestProbe();
        // 3-row data file: missing required 'name' column AND line 2 (first data row = CSV line 2, second data row = CSV line 3) has bad integer
        var csv = "numberofemployees,telephone1\n100,555-0101\nNOT_A_NUMBER,555-0102\n300,555-0103";
        var payload = Payload(JsonSerializer.Serialize(new
        {
            csv_content = csv
        }));

        var result = await ImportOperations.RunAsync(
            probe.Connection, "validate", "account", null, payload, UnexpectedConfirmation);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, probe.TotalWriteCalls);

        var data = Structured(result);
        Assert.IsFalse(data.GetProperty("valid").GetBoolean());
        Assert.IsFalse(data.GetProperty("canSubmit").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("writesPerformed").GetInt32());

        var missingReq = data.GetProperty("missingRequiredColumns").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.Contains(missingReq, "name");

        var rowIssues = data.GetProperty("issues").EnumerateArray()
            .Where(i => i.GetProperty("scope").GetString() == "row_value")
            .ToArray();
        Assert.HasCount(1, rowIssues);
        Assert.AreEqual(3, rowIssues[0].GetProperty("lineNumber").GetInt32());
        Assert.AreEqual(2, rowIssues[0].GetProperty("dataRowNumber").GetInt32());
        Assert.AreEqual("numberofemployees", rowIssues[0].GetProperty("targetAttribute").GetString());
    }

    [TestMethod]
    public async Task Validate_ExceedsMaxFileSize_RejectedWithZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var payload = Payload(JsonSerializer.Serialize(new
        {
            csv_content = "name,numberofemployees\nContoso,100",
            max_file_size_bytes = 10
        }));

        var result = await ImportOperations.RunAsync(
            probe.Connection, "validate", "account", null, payload, UnexpectedConfirmation);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "exceeds limit");
        Assert.AreEqual(0, probe.TotalWriteCalls);
    }

    // ── L579.1: submit & status ─────────────────────────────────────────────

    [TestMethod]
    public async Task Submit_DryRun_ReturnsPlannedStepsWithZeroWrites()
    {
        using var probe = new ImportTestProbe(dryRun: true);
        var payload = Payload(JsonSerializer.Serialize(new
        {
            csv_content = "name,numberofemployees\nContoso,100\nFabrikam,200"
        }));

        var result = await ImportOperations.RunAsync(
            probe.Connection, "submit", "account", null, payload, UnexpectedConfirmation);

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[DryRun] ");
        Assert.AreEqual(0, probe.TotalWriteCalls);

        var data = Structured(result);
        Assert.IsTrue(data.GetProperty("dryRun").GetBoolean());
        Assert.IsFalse(data.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("writesPerformed").GetInt32());
        Assert.AreEqual(5, data.GetProperty("plannedSteps").GetArrayLength());
    }

    [TestMethod]
    public async Task Submit_DeclinedConfirmation_ReturnsBlockedWithZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var payload = Payload(JsonSerializer.Serialize(new
        {
            csv_content = "name,numberofemployees\nContoso,100"
        }));

        var result = await ImportOperations.RunAsync(
            probe.Connection, "submit", "account", null, payload, DeclineConfirmation());

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Blocked] ");
        Assert.AreEqual(0, probe.TotalWriteCalls);
    }

    [TestMethod]
    public async Task Submit_HappyPath_OrchestratesImportImportFileParseTransformImportRecords()
    {
        var prevScale = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        try
        {
            using var probe = new ImportTestProbe();
            var payload = Payload(JsonSerializer.Serialize(new
            {
                csv_content = "name,numberofemployees\nContoso,100\nFabrikam,200\nNorthwind,50",
                file_name = "accounts.csv"
            }));

            var result = await ImportOperations.RunAsync(
                probe.Connection, "submit", "account", null, payload, AcceptConfirmation("confirmDataImportSubmit"));

            Assert.IsFalse(result.IsError == true, Text(result));
            Assert.HasCount(1, probe.CreatedEntities.Where(e => e.LogicalName == "import").ToList());
            Assert.HasCount(1, probe.CreatedEntities.Where(e => e.LogicalName == "importfile").ToList());

            var orderedImportRequests = probe.ExecutedRequests
                .Where(r => r is ParseImportRequest or TransformImportRequest or ImportRecordsImportRequest)
                .Select(r => r.GetType().Name)
                .ToArray();
            CollectionAssert.AreEqual(
                new[] { nameof(ParseImportRequest), nameof(TransformImportRequest), nameof(ImportRecordsImportRequest) },
                orderedImportRequests);

            var data = Structured(result);
            Assert.AreEqual("completed", data.GetProperty("status").GetString());
            Assert.AreEqual(3, data.GetProperty("steps").GetArrayLength());
            Assert.AreEqual("succeeded", data.GetProperty("steps")[0].GetProperty("status").GetString());
            Assert.AreEqual("succeeded", data.GetProperty("steps")[1].GetProperty("status").GetString());
            Assert.AreEqual("succeeded", data.GetProperty("steps")[2].GetProperty("status").GetString());
        }
        finally
        {
            MetadataOperationWaitHelper.WaitScalePercent = prevScale;
        }
    }

    [TestMethod]
    public async Task Submit_TransformStepFails_StopsCleanlyWithoutCallingImportRecords()
    {
        var prevScale = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        try
        {
            using var probe = new ImportTestProbe
            {
                TransformFinalStatusCode = 31 // Failed
            };
            var payload = Payload(JsonSerializer.Serialize(new
            {
                csv_content = "name,numberofemployees\nContoso,100"
            }));

            var result = await ImportOperations.RunAsync(
                probe.Connection, "submit", "account", null, payload, AcceptConfirmation("confirmDataImportSubmit"));

            Assert.IsTrue(result.IsError == true, Text(result));
            StringAssert.StartsWith(Text(result), "[Partial] ");

            // Must call Parse and Transform, but NEVER ImportRecordsImportRequest!
            Assert.AreEqual(1, probe.ExecutedRequests.OfType<ParseImportRequest>().Count());
            Assert.AreEqual(1, probe.ExecutedRequests.OfType<TransformImportRequest>().Count());
            Assert.AreEqual(0, probe.ExecutedRequests.OfType<ImportRecordsImportRequest>().Count());

            var data = Structured(result);
            Assert.AreEqual("interrupted", data.GetProperty("status").GetString());
            Assert.AreEqual("transform", data.GetProperty("failedStep").GetString());
            Assert.AreEqual("skipped", data.GetProperty("steps")[2].GetProperty("status").GetString());
        }
        finally
        {
            MetadataOperationWaitHelper.WaitScalePercent = prevScale;
        }
    }

    [TestMethod]
    public async Task Status_ReadOnly_ReadsImportImportFileAndAsyncOperationsWithoutResubmitting()
    {
        using var probe = new ImportTestProbe();
        var importId = Guid.NewGuid();
        var importFileId = Guid.NewGuid();
        var parseJobId = Guid.NewGuid();

        probe.Imports[importId] = new Entity("import", importId)
        {
            ["name"] = "Accounts Import",
            ["modecode"] = new OptionSetValue(0),
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(4)
        };
        probe.ImportFiles[importFileId] = new Entity("importfile", importFileId)
        {
            ["name"] = "accounts.csv",
            ["source"] = "accounts.csv",
            ["targetentityname"] = "account",
            ["importid"] = new EntityReference("import", importId),
            ["totalcount"] = 3,
            ["successcount"] = 2,
            ["failurecount"] = 1,
            ["partialfailurecount"] = 0,
            ["statuscode"] = new OptionSetValue(4)
        };
        probe.AsyncOperations[parseJobId] = new Entity("asyncoperation", parseJobId)
        {
            ["name"] = "Parse",
            ["regardingobjectid"] = new EntityReference("import", importId),
            ["operationtype"] = new OptionSetValue(12),
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(30)
        };

        var result = await ImportOperations.RunAsync(
            probe.Connection, "status", null, null,
            Payload($$"""{ "import_id": "{{importId:D}}" }"""), UnexpectedConfirmation);

        Assert.IsFalse(result.IsError == true, Text(result));
        // STRICT 0-WRITE PROOF: never re-submits or calls Parse/Transform/ImportRecords!
        Assert.AreEqual(0, probe.TotalWriteCalls);
        Assert.AreEqual(0, probe.ExecutedRequests.OfType<ParseImportRequest>().Count());
        Assert.AreEqual(0, probe.ExecutedRequests.OfType<TransformImportRequest>().Count());
        Assert.AreEqual(0, probe.ExecutedRequests.OfType<ImportRecordsImportRequest>().Count());

        var data = Structured(result);
        Assert.IsFalse(data.GetProperty("reSubmitted").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("writesPerformed").GetInt32());
        Assert.AreEqual(1, data.GetProperty("importFiles").GetArrayLength());
        Assert.AreEqual(1, data.GetProperty("importFiles")[0].GetProperty("failureCount").GetInt32());
        Assert.AreEqual(1, data.GetProperty("jobs").GetArrayLength());
    }

    // ── L579.1: inspect_diagnostics / import_log ────────────────────────────

    [TestMethod]
    public void ImportLog_ByImportFileId_ReturnsPagedLineErrorsWithPiiRedactedAndZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var importFileId = Guid.NewGuid();
        var logId = Guid.NewGuid();

        probe.ImportLogs.Add(new Entity("importlog", logId)
        {
            ["importfileid"] = new EntityReference("importfile", importFileId),
            ["linenumber"] = 2,
            ["sequencenumber"] = 1,
            ["headercolumn"] = "ContactInfo",
            ["columnvalue"] = "alice@contoso.com / 555-867-5309 / 123-45-6789 / Bearer secretToken12345",
            ["errordescription"] = "Invalid type on line 2 for alice@contoso.com (token=abc123xyz)",
            ["errornumber"] = -2147220970,
            ["logphasecode"] = new OptionSetValue(1)
        });
        probe.ImportLogsHasMore = true;
        probe.ImportLogsNextCookie = "<cookie page=\"1\"/>";

        var result = ImportLogInspector.Inspect(
            probe.Connection.OrgService,
            recordId: null,
            maxRecords: 25,
            options: Payload($$"""{ "import_file_id": "{{importFileId:D}}", "page": 1 }"""));

        Assert.IsFalse(result.IsError == true, Text(result));
        // STRICT 0-WRITE PROOF: never writes or re-submits!
        Assert.AreEqual(0, probe.TotalWriteCalls);
        Assert.AreEqual(0, probe.ExecutedRequests.OfType<ParseImportRequest>().Count());
        Assert.AreEqual(0, probe.ExecutedRequests.OfType<TransformImportRequest>().Count());
        Assert.AreEqual(0, probe.ExecutedRequests.OfType<ImportRecordsImportRequest>().Count());

        var data = Structured(result);
        Assert.AreEqual("import_log", data.GetProperty("resource").GetString());
        Assert.IsFalse(data.GetProperty("reSubmitted").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("writesPerformed").GetInt32());
        Assert.IsTrue(data.GetProperty("hasMore").GetBoolean());
        Assert.AreEqual("<cookie page=\"1\"/>", data.GetProperty("nextCursor").GetString());
        Assert.AreEqual(1, data.GetProperty("redactedEntryCount").GetInt32());

        var entry = data.GetProperty("entries")[0];
        Assert.AreEqual(2, entry.GetProperty("lineNumber").GetInt32());
        Assert.AreEqual("ContactInfo", entry.GetProperty("headerColumn").GetString());
        Assert.AreEqual(-2147220970, entry.GetProperty("errorNumber").GetInt32());
        Assert.IsTrue(entry.GetProperty("redacted").GetBoolean());

        var colVal = entry.GetProperty("columnValue").GetString()!;
        Assert.IsFalse(colVal.Contains("alice@contoso.com", StringComparison.OrdinalIgnoreCase), colVal);
        Assert.IsFalse(colVal.Contains("555-867-5309", StringComparison.Ordinal), colVal);
        Assert.IsFalse(colVal.Contains("123-45-6789", StringComparison.Ordinal), colVal);
        Assert.IsFalse(colVal.Contains("secretToken12345", StringComparison.Ordinal), colVal);
        StringAssert.Contains(colVal, "[REDACTED_EMAIL]");
        StringAssert.Contains(colVal, "[REDACTED_PHONE]");
        StringAssert.Contains(colVal, "[REDACTED_SSN]");
        StringAssert.Contains(colVal, "[REDACTED_SECRET]");

        var errDesc = entry.GetProperty("errorDescription").GetString()!;
        Assert.IsFalse(errDesc.Contains("alice@contoso.com", StringComparison.OrdinalIgnoreCase), errDesc);
        Assert.IsFalse(errDesc.Contains("abc123xyz", StringComparison.Ordinal), errDesc);
    }

    [TestMethod]
    public void ImportLog_ByImportId_ResolvesImportFilesAndReturnsErrorsWithZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var importId = Guid.NewGuid();
        var importFileId = Guid.NewGuid();

        probe.ImportFiles[importFileId] = new Entity("importfile", importFileId)
        {
            ["importid"] = new EntityReference("import", importId)
        };
        probe.ImportLogs.Add(new Entity("importlog", Guid.NewGuid())
        {
            ["importfileid"] = new EntityReference("importfile", importFileId),
            ["linenumber"] = 2,
            ["headercolumn"] = "Employees",
            ["columnvalue"] = "NOT_INT",
            ["errordescription"] = "The value is not a valid integer.",
            ["errornumber"] = -2147220989,
            ["logphasecode"] = new OptionSetValue(2)
        });

        var result = ImportLogInspector.Inspect(
            probe.Connection.OrgService,
            recordId: null,
            maxRecords: 50,
            options: Payload($$"""{ "import_id": "{{importId:D}}" }"""));

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, probe.TotalWriteCalls);

        var data = Structured(result);
        Assert.AreEqual(1, data.GetProperty("count").GetInt32());
        Assert.AreEqual(importFileId.ToString("D"), data.GetProperty("importFileIds")[0].GetString());
        Assert.AreEqual(2, data.GetProperty("entries")[0].GetProperty("lineNumber").GetInt32());
    }

    [TestMethod]
    public void ImportLog_MissingIds_ReturnsErrorWithZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var result = ImportLogInspector.Inspect(
            probe.Connection.OrgService, recordId: null, maxRecords: 50, options: Payload("{}"));

        Assert.IsTrue(result.IsError == true, Text(result));
        Assert.AreEqual(0, probe.TotalWriteCalls);
    }

    // ── L579.2: Dataflow (read-only list/detail + explicit write-block) ─────

    [TestMethod]
    public async Task Dataflow_ListDataflows_EmptyResult_ReturnsSuccessWithZeroWrites()
    {
        using var probe = new ImportTestProbe();

        var result = await ImportOperations.RunAsync(
            probe.Connection, "list_dataflows", null, null, Payload("{}"), UnexpectedConfirmation);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, probe.TotalWriteCalls);

        var data = Structured(result);
        Assert.IsTrue(data.GetProperty("separateFromFileImport").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("count").GetInt32());
        Assert.AreEqual(0, data.GetProperty("writesPerformed").GetInt32());
    }

    [TestMethod]
    public async Task Dataflow_DetailDataflow_ReturnsRefreshSettingsAndHistoryWithZeroWrites()
    {
        using var probe = new ImportTestProbe();
        var dfId = Guid.NewGuid();
        probe.Dataflows[dfId] = new Entity("msdyn_dataflow", dfId)
        {
            ["msdyn_name"] = "Nightly ERP Sync",
            ["msdyn_description"] = "Syncs ERP products",
            ["msdyn_refreshsettings"] = "{\"frequency\":\"Daily\"}",
            ["msdyn_refreshhistory"] = "{\"lastStatus\":\"Succeeded\"}",
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(1)
        };

        var result = await ImportOperations.RunAsync(
            probe.Connection, "detail_dataflow", null, dfId.ToString("D"), Payload("{}"), UnexpectedConfirmation);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, probe.TotalWriteCalls);

        var data = Structured(result);
        Assert.IsTrue(data.GetProperty("separateFromFileImport").GetBoolean());
        Assert.AreEqual("Nightly ERP Sync", data.GetProperty("dataflow").GetProperty("name").GetString());
        StringAssert.Contains(data.GetProperty("dataflow").GetProperty("refreshSettings").GetString()!, "Daily");
    }

    [TestMethod]
    public async Task Dataflow_ListDataflows_PermissionDenied_ReturnsFriendlyErrorWithZeroWrites()
    {
        using var probe = new ImportTestProbe { DenyDataflowRead = true };

        var result = await ImportOperations.RunAsync(
            probe.Connection, "list_dataflows", null, null, Payload("{}"), UnexpectedConfirmation);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "Permission denied");
        StringAssert.Contains(Text(result), "msdyn_dataflow");
        Assert.AreEqual(0, probe.TotalWriteCalls);
    }

    [TestMethod]
    [DataRow("create_dataflow")]
    [DataRow("update_dataflow")]
    [DataRow("refresh_dataflow")]
    public async Task Dataflow_WriteOperations_BlockedAsUnsupportedWithZeroWrites(string action)
    {
        using var probe = new ImportTestProbe();

        var result = await ImportOperations.RunAsync(
            probe.Connection, action, null, null,
            Payload("""{ "name": "Blocked DF" }"""), UnexpectedConfirmation);

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Blocked] ");
        StringAssert.Contains(Text(result), "Power Query Dataflows connector");
        Assert.AreEqual(0, probe.TotalWriteCalls);

        var data = Structured(result);
        Assert.AreEqual("unsupported", data.GetProperty("status").GetString());
        Assert.IsFalse(data.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("writesPerformed").GetInt32());
        Assert.IsTrue(data.GetProperty("separateFromFileImport").GetBoolean());
    }

    // ── Helpers & Probe ─────────────────────────────────────────────────────

    private static McpPayload Payload(string json) =>
        McpPayload.From(JsonNode.Parse(json)!.AsObject());

    private static string Text(CallToolResult result) =>
        result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    private static JsonElement Structured(CallToolResult result) =>
        result.StructuredContent!.Value;

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptConfirmation(string fieldName) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [fieldName] = JsonDocument.Parse("true").RootElement.Clone()
            }
        });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> DeclineConfirmation() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static Task<ElicitResult> UnexpectedConfirmation(ElicitRequestParams _, CancellationToken __) =>
        throw new AssertFailedException("Confirmation should not have been requested for this path.");

    private static Entity MakeImportMap(Guid id, string name) => new("importmap", id)
    {
        ["name"] = name,
        ["source"] = "Standard",
        ["entitiesperfile"] = new OptionSetValue(1),
        ["importmaptype"] = new OptionSetValue(1),
        ["statecode"] = new OptionSetValue(0),
        ["statuscode"] = new OptionSetValue(1)
    };

    private static Entity MakeColumnMapping(
        Guid id, Guid mapId, string srcEntity, string srcAttr, string tgtEntity, string tgtAttr) => new("columnmapping", id)
        {
            ["importmapid"] = new EntityReference("importmap", mapId),
            ["sourceentityname"] = srcEntity,
            ["sourceattributename"] = srcAttr,
            ["targetentityname"] = tgtEntity,
            ["targetattributename"] = tgtAttr,
            ["processcode"] = new OptionSetValue(1)
        };

    private sealed class ImportTestProbe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly Dictionary<string, EntityMetadata> _entities;

        internal ConnectionBundle Connection { get; }
        internal Dictionary<Guid, Entity> ImportMaps { get; } = [];
        internal Dictionary<Guid, Entity> ColumnMappings { get; } = [];
        internal Dictionary<Guid, Entity> Imports { get; } = [];
        internal Dictionary<Guid, Entity> ImportFiles { get; } = [];
        internal Dictionary<Guid, Entity> AsyncOperations { get; } = [];
        internal Dictionary<Guid, Entity> Dataflows { get; } = [];
        internal List<Entity> ImportLogs { get; } = [];
        internal bool ImportLogsHasMore { get; set; }
        internal string? ImportLogsNextCookie { get; set; }
        internal bool DenyDataflowRead { get; set; }
        internal int ParseFinalStatusCode { get; set; } = 30;
        internal int TransformFinalStatusCode { get; set; } = 30;
        internal int ImportRecordsFinalStatusCode { get; set; } = 30;

        internal List<Entity> CreatedEntities { get; } = [];
        internal List<Entity> UpdatedEntities { get; } = [];
        internal List<(string LogicalName, Guid Id)> DeletedEntities { get; } = [];
        internal List<OrganizationRequest> ExecutedRequests { get; } = [];

        internal int TotalWriteCalls =>
            CreatedEntities.Count +
            UpdatedEntities.Count +
            DeletedEntities.Count +
            ExecutedRequests.Count(r =>
                r is ParseImportRequest or TransformImportRequest or ImportRecordsImportRequest
                    or CreateRequest or UpdateRequest or DeleteRequest);

        internal ImportTestProbe(bool dryRun = false)
        {
            _fake.CloneReturnsNull = true;
            Connection = new ConnectionBundle(
                "default", _fake.Client, dryRun, null, _fake.Client, _fake.Client, new TestConnectionInfo(), null, null);

            var nameAttr = TestMetadata.String("name", "Account Name", 160);
            SetAttrProp(nameAttr, nameof(AttributeMetadata.RequiredLevel),
                new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired));
            SetAttrProp(nameAttr, nameof(AttributeMetadata.IsValidForCreate), (bool?)true);

            var empAttr = TestMetadata.Integer("numberofemployees", "Number of Employees");
            SetAttrProp(empAttr, nameof(AttributeMetadata.IsValidForCreate), (bool?)true);

            var phoneAttr = TestMetadata.String("telephone1", "Main Phone", 50);
            SetAttrProp(phoneAttr, nameof(AttributeMetadata.IsValidForCreate), (bool?)true);

            var accountMeta = TestMetadata.Entity("account", "Account", nameAttr, empAttr, phoneAttr);
            _entities = new Dictionary<string, EntityMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["account"] = accountMeta
            };

            _fake.OnCreate = entity =>
            {
                var id = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
                entity.Id = id;
                CreatedEntities.Add(entity);
                switch (entity.LogicalName)
                {
                    case "importmap": ImportMaps[id] = entity; break;
                    case "columnmapping": ColumnMappings[id] = entity; break;
                    case "import": Imports[id] = entity; break;
                    case "importfile":
                        entity["totalcount"] = 3;
                        entity["successcount"] = 3;
                        entity["failurecount"] = 0;
                        entity["partialfailurecount"] = 0;
                        entity["statuscode"] = new OptionSetValue(4);
                        ImportFiles[id] = entity;
                        break;
                }
                return id;
            };

            _fake.OnUpdate = entity =>
            {
                UpdatedEntities.Add(entity);
            };

            _fake.OnDelete = (logicalName, id) =>
            {
                DeletedEntities.Add((logicalName, id));
                switch (logicalName)
                {
                    case "importmap": ImportMaps.Remove(id); break;
                    case "columnmapping": ColumnMappings.Remove(id); break;
                }
            };

            _fake.OnRetrieve = (logicalName, id, _) =>
            {
                if (logicalName == "msdyn_dataflow" && DenyDataflowRead)
                    throw PermissionDenied("prvReadmsdyn_dataflow");

                var store = logicalName switch
                {
                    "importmap" => ImportMaps,
                    "columnmapping" => ColumnMappings,
                    "import" => Imports,
                    "importfile" => ImportFiles,
                    "asyncoperation" => AsyncOperations,
                    "msdyn_dataflow" => Dataflows,
                    _ => null
                };

                if (store != null && store.TryGetValue(id, out var found))
                    return found;

                throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217), Message = $"{logicalName} With Id = {id:D} Does Not Exist" },
                    new FaultReason("Not Found"));
            };

            _fake.OnRetrieveMultiple = query =>
            {
                var qe = (QueryExpression)query;
                if (qe.EntityName == "msdyn_dataflow" && DenyDataflowRead)
                    throw PermissionDenied("prvReadmsdyn_dataflow");

                return qe.EntityName switch
                {
                    "importmap" => new EntityCollection(ImportMaps.Values.ToList()) { TotalRecordCount = ImportMaps.Count },
                    "columnmapping" => FilterByGuidCondition(ColumnMappings.Values, qe, "importmapid"),
                    "importfile" => FilterByGuidCondition(ImportFiles.Values, qe, "importid"),
                    "asyncoperation" => FilterByGuidCondition(AsyncOperations.Values, qe, "regardingobjectid"),
                    "msdyn_dataflow" => new EntityCollection(Dataflows.Values.ToList()) { TotalRecordCount = Dataflows.Count },
                    "importlog" => new EntityCollection(ImportLogs.ToList())
                    {
                        TotalRecordCount = ImportLogs.Count,
                        MoreRecords = ImportLogsHasMore,
                        PagingCookie = ImportLogsNextCookie
                    },
                    _ => new EntityCollection()
                };
            };

            _fake.OnExecute = request =>
            {
                ExecutedRequests.Add(request);
                return request switch
                {
                    WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
                    RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
                    {
                        Results = { ["EntityMetadata"] = _entities.Values.ToArray() }
                    },
                    RetrieveEntityRequest r => new RetrieveEntityResponse
                    {
                        Results = { ["EntityMetadata"] = _entities[r.LogicalName] }
                    },
                    ParseImportRequest p => RegisterAsyncJob(p.ImportId, 12, ParseFinalStatusCode, new ParseImportResponse()),
                    TransformImportRequest t => RegisterAsyncJob(t.ImportId, 13, TransformFinalStatusCode, new TransformImportResponse()),
                    ImportRecordsImportRequest i => RegisterAsyncJob(i.ImportId, 14, ImportRecordsFinalStatusCode, new ImportRecordsImportResponse()),
                    _ => throw new InvalidOperationException($"Unexpected SDK request '{request.RequestName}'.")
                };
            };
        }

        private OrganizationResponse RegisterAsyncJob(Guid importId, int opType, int finalStatusCode, OrganizationResponse response)
        {
            var jobId = Guid.NewGuid();
            AsyncOperations[jobId] = new Entity("asyncoperation", jobId)
            {
                ["regardingobjectid"] = new EntityReference("import", importId),
                ["operationtype"] = new OptionSetValue(opType),
                ["statecode"] = new OptionSetValue(3),
                ["statuscode"] = new OptionSetValue(finalStatusCode),
                ["friendlymessage"] = finalStatusCode == 30 ? "Succeeded" : "Step failed"
            };
            response.Results["AsyncOperationId"] = jobId;
            return response;
        }

        private static EntityCollection FilterByGuidCondition(IEnumerable<Entity> source, QueryExpression qe, string attrName)
        {
            var cond = qe.Criteria.Conditions.FirstOrDefault(c =>
                string.Equals(c.AttributeName, attrName, StringComparison.OrdinalIgnoreCase));
            if (cond?.Values is { Count: > 0 } && cond.Values[0] is Guid targetId)
            {
                var matched = source
                    .Where(e => e.GetAttributeValue<EntityReference>(attrName)?.Id == targetId)
                    .ToList();
                return new EntityCollection(matched) { TotalRecordCount = matched.Count };
            }
            var all = source.ToList();
            return new EntityCollection(all) { TotalRecordCount = all.Count };
        }

        private static FaultException<OrganizationServiceFault> PermissionDenied(string priv) =>
            new(new OrganizationServiceFault
            {
                ErrorCode = unchecked((int)0x80040220),
                Message = $"Principal user is missing {priv} privilege."
            }, new FaultReason("Privilege Denied"));

        private static void SetAttrProp(AttributeMetadata attr, string name, object? value) =>
            typeof(AttributeMetadata).GetProperty(name, BindingFlags.Public | BindingFlags.Instance)!.SetValue(attr, value);

        public void Dispose() => _fake.Dispose();
    }

    private sealed class TestConnectionInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://example.crm.dynamics.com");
        public string ConnectedOrgFriendlyName => "Example";
        public string ConnectedOrgUniqueName => "example";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}
