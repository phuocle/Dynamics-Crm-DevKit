#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Infrastructure;

[TestClass, DoNotParallelize]
public sealed class Wave1TokenOptimizationTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-wave1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private static string Text(CallToolResult r) => ((TextContentBlock)r.Content[0]).Text;

    [TestMethod]
    public void ManageRecordRead_NormalRecord_DoesNotDuplicateFieldsInSummary()
    {
        var id = Guid.NewGuid();
        var entity = new Entity("account", id)
        {
            ["name"] = "Contoso Corp",
            ["description"] = "Short description"
        };
        var accountMeta = TestMetadata.Entity("account", "Account",
            TestMetadata.String("name", "Name"),
            TestMetadata.String("description", "Description"));
        using var fake = new FakeSdkClient
        {
            OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } },
                _ => throw new InvalidOperationException(req.RequestName)
            },
            OnRetrieve = (_, _, _) => entity
        };
        var tool = new ManageRecordTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "test"
        };

        var prevClient = McpToolResults.ClientName;
        try
        {
            McpToolResults.ClientName = "Antigravity";
            var result = tool.manage_record(action: "read", entity_name: "account", record_id: id.ToString());
            Assert.IsFalse(result.IsError == true);

            var text = Text(result);
            var summaryLine = text.Split('\n')[0];
            StringAssert.Contains(summaryLine, $"Read 'account' record {id} (2 field(s)).");
            Assert.IsFalse(summaryLine.Contains("Contoso Corp", StringComparison.Ordinal),
                "Summary line must not repeat record field values.");

            var sc = result.StructuredContent!.Value;
            Assert.IsFalse(sc.GetProperty("summary").GetString()!.Contains("Contoso Corp", StringComparison.Ordinal));
            Assert.AreEqual("Contoso Corp", sc.GetProperty("fields").GetProperty("name").GetString());
            Assert.IsFalse(sc.TryGetProperty("filePath", out _));
        }
        finally
        {
            McpToolResults.ClientName = prevClient;
        }
    }

    [TestMethod]
    public void ManageRecordRead_OversizedField_OffloadsFullJsonToFileWithHint()
    {
        var id = Guid.NewGuid();
        var hugeBody = new string('X', ManageRecordTool.ReadFieldCharLimit + 1000);
        var entity = new Entity("email", id)
        {
            ["subject"] = "Large Email",
            ["description"] = hugeBody
        };
        var emailMeta = TestMetadata.Entity("email", "Email",
            TestMetadata.String("subject", "Subject"),
            TestMetadata.String("description", "Description"));
        using var fake = new FakeSdkClient
        {
            OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { emailMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = emailMeta } },
                _ => throw new InvalidOperationException(req.RequestName)
            },
            OnRetrieve = (_, _, _) => entity
        };
        var tool = new ManageRecordTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "dev"
        };

        var result = tool.manage_record(action: "read", entity_name: "email", record_id: id.ToString());
        Assert.IsFalse(result.IsError == true);

        var sc = result.StructuredContent!.Value;
        var filePath = sc.GetProperty("filePath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(filePath));
        Assert.IsTrue(File.Exists(filePath!), $"Expected offloaded file at {filePath}");

        var inlineDesc = sc.GetProperty("fields").GetProperty("description").GetString()!;
        Assert.IsTrue(inlineDesc.Length < 700, "Inline oversized field should be truncated.");
        StringAssert.Contains(inlineDesc, "full value in file");

        var truncated = sc.GetProperty("truncatedFields").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.Contains(truncated, "description");
        StringAssert.Contains(sc.GetProperty("hint").GetString()!, "grep");

        var saved = File.ReadAllText(filePath!);
        StringAssert.Contains(saved, hugeBody);
    }

    [TestMethod]
    public async Task UpsertRecords_Over20Items_OffloadsReceiptToFileAndReturnsCompactPreview()
    {
        var accountMeta = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"));
        using var fake = new FakeSdkClient
        {
            OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } },
                ExecuteMultipleRequest multi => BuildCreateMultipleResponse(multi),
                _ => throw new InvalidOperationException(req.RequestName)
            },
            OnCreate = _ => Guid.NewGuid()
        };

        var tool = new UpsertRecordsTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "dev"
        };
        var records = Enumerable.Range(1, 25).Select(i => new { name = $"Account {i}" });
        var result = await tool.upsert_records("account", JsonSerializer.Serialize(records), max_parallelism: 1);

        Assert.IsFalse(result.IsError == true, Text(result));
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual(25, sc.GetProperty("total").GetInt32());
        Assert.AreEqual(25, sc.GetProperty("succeeded").GetInt32());
        Assert.IsTrue(sc.GetProperty("itemsTruncated").GetBoolean());
        Assert.AreEqual(10, sc.GetProperty("itemsPreviewCount").GetInt32());
        Assert.AreEqual(10, sc.GetProperty("items").GetArrayLength());

        var filePath = sc.GetProperty("filePath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(filePath));
        Assert.IsTrue(File.Exists(filePath!));
        StringAssert.Contains(sc.GetProperty("hint").GetString()!, "grep");

        using var doc = JsonDocument.Parse(File.ReadAllText(filePath!));
        Assert.AreEqual(25, doc.RootElement.GetProperty("items").GetArrayLength());
    }

    [TestMethod]
    public async Task ManageFormList_NameFilterWithExplicitIncludeFormXmlFalse_OmitsFormXml()
    {
        var formId = Guid.NewGuid();
        var accountMeta = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"));
        var form = new Entity("systemform", formId)
        {
            ["formid"] = formId,
            ["name"] = "Account Main",
            ["type"] = new OptionSetValue(2),
            ["objecttypecode"] = "account",
            ["formactivationstate"] = new OptionSetValue(1),
            ["isdefault"] = true,
            ["ismanaged"] = false,
            ["version"] = 3,
            ["formxml"] = "<form><tabs><tab name='general'/></tabs></form>"
        };
        using var fake = new FakeSdkClient
        {
            OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } },
                Microsoft.Crm.Sdk.Messages.RetrieveUnpublishedRequest => new Microsoft.Crm.Sdk.Messages.RetrieveUnpublishedResponse { Results = { ["Entity"] = form } },
                _ => throw new InvalidOperationException(req.RequestName)
            },
            OnRetrieve = (_, _, _) => form,
            OnRetrieveMultiple = _ => new EntityCollection([form])
        };

        var tool = new ManageFormTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false));
        var result = await tool.manage_form(null!, "list", "account", form_name: "Main", include_formxml: false);

        Assert.IsFalse(result.IsError == true, Text(result));
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual("detail", sc.GetProperty("action").GetString());
        Assert.IsFalse(sc.TryGetProperty("formXml", out _), "Explicit include_formxml=false must omit formXml on single-match list.");
    }

    [TestMethod]
    public void WorkflowEntry_Steps_IsOmittedFromSerializedJson()
    {
        var entry = new WorkflowEntry
        {
            WorkflowId = Guid.NewGuid().ToString(),
            Name = "Sample Workflow",
            WorkflowText = "STEP 1: Stop workflow (Succeeded)",
            Steps = [new WorkflowStepNode { StepType = "StopWorkflow", Status = "Succeeded" }]
        };

        var json = JsonSerializer.Serialize(entry);
        using var doc = JsonDocument.Parse(json);
        Assert.AreEqual("STEP 1: Stop workflow (Succeeded)", doc.RootElement.GetProperty("workflowText").GetString());
        Assert.IsFalse(doc.RootElement.TryGetProperty("steps", out _), "WorkflowEntry.Steps must be JsonIgnored.");
    }

    [TestMethod]
    public async Task GenerateDemoData_DeduplicatesEmptyPicklistWarnings_AndCapsDryRunPreviewToFive()
    {
        var emptyPicklist = new PicklistAttributeMetadata { LogicalName = "new_emptychoice", OptionSet = new OptionSetMetadata() };
        typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.IsValidForCreate))!.SetValue(emptyPicklist, true);
        var accountMeta = TestMetadata.Entity("account", "Account",
            TestMetadata.String("name", "Name"),
            emptyPicklist);

        using var fake = new FakeSdkClient
        {
            OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } },
                _ => throw new InvalidOperationException(req.RequestName)
            }
        };

        var dryTool = new GenerateDemoDataTool(fake.Client, new McpDryRunOptions { DryRun = true });
        var dryResult = await dryTool.generate_demo_data(null!, "account", "2026-01-01", "2026-01-31", count: 15, fields: "name,new_emptychoice", seed: 42);
        Assert.IsFalse(dryResult.IsError == true, Text(dryResult));

        var sc = dryResult.StructuredContent!.Value;
        Assert.AreEqual(15, sc.GetProperty("recordsGenerated").GetInt32());
        Assert.AreEqual(5, sc.GetProperty("records").GetArrayLength(), "DryRun must cap inline records preview at 5.");
        var warnings = sc.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.AreEqual(1, warnings.Count(w => w != null && w.Contains("new_emptychoice")),
            "Identical empty-picklist warning must be deduplicated across all 15 records.");
    }

    private static ExecuteMultipleResponse BuildCreateMultipleResponse(ExecuteMultipleRequest request)
    {
        var responses = new ExecuteMultipleResponseItemCollection();
        for (var i = 0; i < request.Requests.Count; i++)
        {
            responses.Add(new ExecuteMultipleResponseItem
            {
                RequestIndex = i,
                Response = new CreateResponse { Results = { ["id"] = Guid.NewGuid() } }
            });
        }
        return new ExecuteMultipleResponse { Results = { ["Responses"] = responses } };
    }
}
