#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;

[TestClass, DoNotParallelize]
public sealed class Wave2TokenOptimizationTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-wave2-" + Guid.NewGuid().ToString("N"));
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
    public void QueryExportHelper_DualThreshold_TriggersOnBytesAndHardLimitsOnNone()
    {
        // Under both thresholds in auto mode => stays inline
        Assert.IsFalse(QueryExportHelper.ShouldExport("auto", 50, 10_000, out _, out _, out _));

        // Under 500 rows but > 24 KB in auto mode => auto-exports to json
        Assert.IsTrue(QueryExportHelper.ShouldExport("auto", 50, QueryExportHelper.AutoExportByteThreshold + 100, out var fmt1, out var auto1, out var reason1));
        Assert.AreEqual("json", fmt1);
        Assert.IsTrue(auto1);
        StringAssert.Contains(reason1, "24 KB");

        // export_format='none' explicitly disables auto-export
        Assert.IsFalse(QueryExportHelper.ShouldExport("none", 500, 60_000, out _, out _, out _));
        Assert.IsFalse(QueryExportHelper.ShouldExport("none", 501, QueryExportHelper.HardInlineByteLimit + 100, out _, out _, out _));
    }

    [TestMethod]
    public void GetSolutionComponents_Over300Components_OffloadsToFileWithPreviewAndSummary()
    {
        var solId = Guid.NewGuid();
        var sol = new Entity("solution", solId)
        {
            ["solutionid"] = solId,
            ["uniquename"] = "BigSolution",
            ["friendlyname"] = "Big Solution",
            ["version"] = "1.0.0.0",
            ["ismanaged"] = false
        };
        var components = Enumerable.Range(1, 320).Select(i => new Entity("solutioncomponent", Guid.NewGuid())
        {
            ["objectid"] = Guid.NewGuid(),
            ["componenttype"] = new OptionSetValue(61)
        }).ToList();

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "solution"
                ? new EntityCollection([sol])
                : q is QueryExpression qe2 && qe2.EntityName == "solutioncomponent"
                    ? new EntityCollection(components)
                    : new EntityCollection()
        };

        var tool = new GetSolutionComponentsTool(fake.Client)
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "dev"
        };
        var result = tool.get_solution_components("BigSolution");

        Assert.IsFalse(result.IsError == true, Text(result));
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual(320, sc.GetProperty("totalComponents").GetInt32());
        Assert.IsTrue(sc.GetProperty("componentsTruncated").GetBoolean());
        Assert.AreEqual(50, sc.GetProperty("componentsPreviewCount").GetInt32());
        Assert.AreEqual(50, sc.GetProperty("components").GetArrayLength());

        var filePath = sc.GetProperty("filePath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(filePath));
        Assert.IsTrue(File.Exists(filePath!));
        StringAssert.Contains(sc.GetProperty("hint").GetString()!, "grep");

        using var doc = JsonDocument.Parse(File.ReadAllText(filePath!));
        Assert.AreEqual(320, doc.RootElement.GetProperty("components").GetArrayLength());
        Assert.AreEqual(1, doc.RootElement.GetProperty("summary").GetArrayLength());
    }

    [TestMethod]
    public void ManageDeletedRecordsList_Over100Records_OffloadsToFileWithPreview()
    {
        var accountMeta = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"));
        var deleted = Enumerable.Range(1, 120).Select(i => new Entity("account", Guid.NewGuid())
        {
            ["name"] = $"Deleted Account {i}",
            ["modifiedon"] = DateTime.UtcNow
        }).ToList();

        using var fake = new FakeSdkClient
        {
            OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } },
                _ => throw new InvalidOperationException(req.RequestName)
            },
            OnRetrieveMultiple = q => q is FetchExpression
                ? new EntityCollection(deleted)
                : new EntityCollection()
        };

        var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false), null!)
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "dev"
        };
        var result = tool.manage_deleted_records("list", "account", max_records: 200);

        Assert.IsFalse(result.IsError == true, Text(result));
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual(120, sc.GetProperty("totalCount").GetInt32());
        Assert.IsTrue(sc.GetProperty("recordsTruncated").GetBoolean());
        Assert.AreEqual(20, sc.GetProperty("recordsPreviewCount").GetInt32());
        Assert.AreEqual(20, sc.GetProperty("records").GetArrayLength());

        var filePath = sc.GetProperty("filePath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(filePath));
        Assert.IsTrue(File.Exists(filePath!));
        StringAssert.Contains(sc.GetProperty("hint").GetString()!, "grep");
    }

    [TestMethod]
    public void GetFlowsDetail_LargeClientData_OffloadsDefinitionToFile()
    {
        var flowId = Guid.NewGuid();
        var actions = Enumerable.Range(1, 300).ToDictionary(
            i => $"Action_Step_With_Long_Descriptive_Name_{i:D3}",
            i => new
            {
                type = "OpenApiConnection",
                kind = "ApiConnection",
                inputs = new
                {
                    host = new
                    {
                        operationId = $"PerformDataverseOperation_{i:D3}",
                        apiId = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps",
                        connectionName = "shared_commondataserviceforapps"
                    }
                }
            });
        var bigPayload = JsonSerializer.Serialize(new
        {
            properties = new
            {
                definition = new
                {
                    triggers = new { manual = new { type = "Request" } },
                    actions
                }
            }
        });
        var flow = new Entity("workflow", flowId)
        {
            ["workflowid"] = flowId,
            ["name"] = "Huge Cloud Flow",
            ["statecode"] = new OptionSetValue(1),
            ["ismanaged"] = false,
            ["clientdata"] = bigPayload,
            ["clientdataiscompressed"] = false
        };

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q => q is FetchExpression fe && fe.Query.Contains("workflowid")
                ? new EntityCollection([flow])
                : new EntityCollection()
        };

        var tool = new GetFlowsTool(fake.Client)
        {
            WorkspaceFolder = _tempDir,
            EnvironmentLabel = "dev"
        };
        var result = tool.get_flows(flow_id: flowId.ToString(), include_definition: true);

        Assert.IsFalse(result.IsError == true, Text(result));
        var sc = result.StructuredContent!.Value;
        var flowNode = sc.GetProperty("flows")[0];
        Assert.AreEqual("offloaded_to_file", flowNode.GetProperty("definitionStatus").GetString());
        Assert.IsFalse(flowNode.TryGetProperty("definition", out _));

        var filePath = flowNode.GetProperty("definitionFilePath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(filePath));
        Assert.IsTrue(File.Exists(filePath!));
        StringAssert.Contains(sc.GetProperty("hint").GetString()!, "grep");
    }

    [TestMethod]
    public async Task ManageRoleDetail_UnfilteredOver200Privileges_OffloadsToFileWithPreview()
    {
        var roleId = Guid.NewGuid();
        var role = new Entity("role", roleId)
        {
            ["roleid"] = roleId,
            ["name"] = "Mega Role",
            ["ismanaged"] = false
        };
        var privs = Enumerable.Range(1, 220).Select(i => new Entity("roleprivileges", Guid.NewGuid())
        {
            ["privilegedepthmask"] = 8,
            ["priv.name"] = new AliasedValue("privilege", "name", $"prvReadEntity{i:D3}")
        }).ToList();

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "role"
                ? new EntityCollection([role])
                : new EntityCollection(privs)
        };

        var tool = new ManageRoleTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            WorkspaceFolder = _tempDir,
            _envFolder = "dev"
        };
        var result = await tool.manage_role(null!, "detail", role_id: roleId.ToString());

        Assert.IsFalse(result.IsError == true, Text(result));
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual(220, sc.GetProperty("totalCount").GetInt32());
        Assert.IsTrue(sc.GetProperty("privilegesTruncated").GetBoolean());
        Assert.AreEqual(25, sc.GetProperty("privilegeGroups").GetArrayLength());

        var filePath = sc.GetProperty("filePath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(filePath));
        Assert.IsTrue(File.Exists(filePath!));
        StringAssert.Contains(sc.GetProperty("hint").GetString()!, "entity_name");
    }
}
