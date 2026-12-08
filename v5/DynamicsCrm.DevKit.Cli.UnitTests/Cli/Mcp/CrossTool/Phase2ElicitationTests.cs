#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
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
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Phase2ElicitationTests
{
    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Decline() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Accept(string field, string? extraTextField = null, string? extraTextValue = null) =>
        (_, _) =>
        {
            var content = new Dictionary<string, JsonElement>
            {
                [field] = JsonDocument.Parse("true").RootElement
            };
            if (extraTextField != null && extraTextValue != null)
                content[extraTextField] = JsonSerializer.SerializeToElement(extraTextValue);
            return Task.FromResult(new ElicitResult { Action = "accept", Content = content });
        };

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool bypass = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://phase2-test.crm.dynamics.com"));
        return new ConnectionBundle("dev", fake.Client, false, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    [TestMethod]
    public void ManageRecord_Delete_ReadsPrimaryNameAndEnforcesRowVersionWhenSupported()
    {
        using var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();
        DeleteRequest? capturedDelete = null;
        string? capturedPrompt = null;

        var meta = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"));
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(meta, "name");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(meta, true);

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { meta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            DeleteRequest del => HandleDelete(del),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnRetrieve = (_, id, _) => new Entity("account", id)
        {
            ["name"] = "Contoso Ltd",
            RowVersion = "rv-98765"
        };

        OrganizationResponse HandleDelete(DeleteRequest del)
        {
            capturedDelete = del;
            return new DeleteResponse();
        }

        var tool = new ManageRecordTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false))
        {
            EnvironmentLabel = "prod",
            AskUser = (req, _) =>
            {
                capturedPrompt = req.Message;
                return Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement> { ["confirmDeleteRecord"] = JsonDocument.Parse("true").RootElement }
                });
            }
        };

        var result = tool.manage_record(action: "delete", entity_name: "account", record_id: recordId.ToString("D"));
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsNotNull(capturedPrompt);
        StringAssert.Contains(capturedPrompt, "Contoso Ltd");
        StringAssert.Contains(capturedPrompt, "Recycle Bin");
        Assert.IsNotNull(capturedDelete);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, capturedDelete.ConcurrencyBehavior);
        Assert.AreEqual("rv-98765", capturedDelete.Target.RowVersion);
    }

    [TestMethod]
    public async Task BulkDeleteJob_FullTableRequiresExactTableNameConfirmation()
    {
        using var fake = new FakeSdkClient();
        var meta = TestMetadata.Entity("account", "Account");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(meta, "accountid");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(meta, "name");
        var submitted = false;

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            RetrieveTotalRecordCountRequest => new RetrieveTotalRecordCountResponse
            {
                Results = { ["EntityRecordCountCollection"] = new EntityRecordCountCollection { ["account"] = 42L } }
            },
            BulkDeleteRequest => MarkSubmitted(),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new[]
        {
            new Entity("account", Guid.NewGuid()) { ["name"] = "Alpha Corp" }
        });

        OrganizationResponse MarkSubmitted()
        {
            submitted = true;
            return new BulkDeleteResponse { Results = { ["JobId"] = Guid.NewGuid() } };
        }

        var conn = MakeBundle(fake);

        // Wrong table name typed -> Blocked (IsError=false, executed=false), NOT submitted
        var wrongName = await BulkDeleteJob.SubmitAsync(conn, "account", null, null, false, false,
            Accept("confirmDeleteJob", "confirmTableName", "contact"), CancellationToken.None);
        Assert.IsFalse(wrongName.IsError == true, Text(wrongName));
        StringAssert.StartsWith(Text(wrongName), "[Blocked] ");
        Assert.IsFalse(wrongName.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.IsFalse(submitted);

        // Exact table name typed -> Accepted and submitted; message includes sample & ALL RECORDS warning
        string? seenMessage = null;
        var rightName = await BulkDeleteJob.SubmitAsync(conn, "account", null, null, false, false,
            (req, ct) =>
            {
                seenMessage = req.Message;
                return Accept("confirmDeleteJob", "confirmTableName", "account")(req, ct);
            }, CancellationToken.None);
        Assert.IsFalse(rightName.IsError == true, Text(rightName));
        Assert.IsTrue(submitted);
        StringAssert.Contains(seenMessage!, "ALL RECORDS IN TABLE");
        StringAssert.Contains(seenMessage!, "Alpha Corp");
    }

    [TestMethod]
    public void ManageDeletedRecords_TurnOff_RequiresElicitation()
    {
        using var fake = new FakeSdkClient();
        var setStateCalled = false;
        var orgRow = new Entity("recyclebinconfig", Guid.NewGuid())
        {
            ["name"] = "organization",
            ["statecode"] = new OptionSetValue(0),
            ["isreadyforrecyclebin"] = true
        };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            SetStateRequest => MarkSetState(),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "recyclebinconfig"
            ? new EntityCollection(new[] { orgRow })
            : new EntityCollection(new[] { new Entity("role") { ["name"] = "System Administrator" } });

        OrganizationResponse MarkSetState()
        {
            setStateCalled = true;
            return new SetStateResponse();
        }

        var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), A.Fake<IWebApiExecutor>());

        var unsupported = tool.manage_deleted_records(action: "turn", turn: "off");
        Assert.IsFalse(unsupported.IsError == true, Text(unsupported));
        StringAssert.StartsWith(Text(unsupported), "[Blocked] ");
        StringAssert.Contains(Text(unsupported), "DO NOT attempt to perform this action using another tool");
        Assert.IsFalse(unsupported.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.IsFalse(setStateCalled);

        tool.AskUser = Decline();
        var declined = tool.manage_deleted_records(action: "turn", turn: "off");
        Assert.IsFalse(declined.IsError == true, Text(declined));
        Assert.IsFalse(setStateCalled);

        tool.AskUser = Accept("confirmDisableRecycleBin");
        var accepted = tool.manage_deleted_records(action: "turn", turn: "off");
        Assert.IsFalse(accepted.IsError == true, Text(accepted));
        Assert.IsTrue(setStateCalled);
    }

    [TestMethod]
    public async Task SolutionManagement_ClonePatch_RequiresSysAdminAndElicitation()
    {
        using var fake = new FakeSdkClient();
        var isAdmin = false;
        var cloned = false;
        var sol = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "MyCustomSol",
            ["friendlyname"] = "My Custom Sol",
            ["version"] = "1.0.0.0",
            ["ismanaged"] = false
        };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            CloneAsPatchRequest => MarkCloned(),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "solution"
            ? new EntityCollection(new[] { sol })
            : isAdmin
                ? new EntityCollection(new[] { new Entity("role") { ["name"] = "System Administrator" } })
                : new EntityCollection();

        OrganizationResponse MarkCloned()
        {
            cloned = true;
            return new CloneAsPatchResponse { Results = { ["SolutionId"] = Guid.NewGuid() } };
        }

        var conn = MakeBundle(fake);

        // Non-admin blocked before Elicitation
        var nonAdmin = await SolutionManagement.RunAsync(conn, "clone_patch", "MyCustomSol", McpPayload.From(null), () => Task.FromResult<string?>(null), Accept("confirmClonePatch"), CancellationToken.None);
        Assert.IsTrue(nonAdmin.IsError == true, Text(nonAdmin));
        StringAssert.Contains(Text(nonAdmin), "System Administrator");
        Assert.IsFalse(cloned);

        // Admin without Elicitation -> Blocked (IsError=false, executed=false)
        isAdmin = true;
        var unsupported = await SolutionManagement.RunAsync(conn, "clone_patch", "MyCustomSol", McpPayload.From(null), () => Task.FromResult<string?>(null), null, CancellationToken.None);
        Assert.IsFalse(unsupported.IsError == true, Text(unsupported));
        StringAssert.StartsWith(Text(unsupported), "[Blocked] ");
        Assert.IsFalse(unsupported.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.IsFalse(cloned);

        // Admin with Elicitation accepted -> Succeeds
        var ok = await SolutionManagement.RunAsync(conn, "clone_patch", "MyCustomSol", McpPayload.From(null), () => Task.FromResult<string?>(null), Accept("confirmClonePatch"), CancellationToken.None);
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.IsTrue(cloned);
    }

    [TestMethod]
    public async Task ManageDashboard_PowerBiDelete_RequiresElicitation()
    {
        using var fake = new FakeSdkClient();
        var deleted = false;
        var pbiGuid = Guid.NewGuid();
        var id = pbiGuid.ToString("D");
        fake.OnRetrieveMultiple = _ => new EntityCollection([new Entity("powerbidashboard", pbiGuid)
        {
            ["name"] = "Sales Power BI",
            ["groupid"] = "grp-1",
            ["dashboardid"] = "dash-1"
        }]);
        fake.OnDelete = (_, _) => deleted = true;
        var conn = MakeBundle(fake);
        var payload = McpPayload.From(new JsonObject { ["kind"] = "powerbi" });
        var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"devkit-pbi-elicit-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(tempDir);
        try
        {
            var unsupported = await ManageDashboardTool.RunAsync(conn, "delete", null, id, null, null, payload, () => Task.FromResult(tempDir), CancellationToken.None, null);
            Assert.IsFalse(unsupported.IsError == true, Text(unsupported));
            StringAssert.StartsWith(Text(unsupported), "[Blocked] ");
            Assert.IsFalse(unsupported.StructuredContent!.Value.GetProperty("executed").GetBoolean());
            Assert.IsFalse(deleted);

            var declined = await ManageDashboardTool.RunAsync(conn, "delete", null, id, null, null, payload, () => Task.FromResult(tempDir), CancellationToken.None, Decline());
            Assert.IsFalse(declined.IsError == true, Text(declined));
            Assert.IsFalse(deleted);

            var ok = await ManageDashboardTool.RunAsync(conn, "delete", null, id, null, null, payload, () => Task.FromResult(tempDir), CancellationToken.None, Accept("confirmDeletePowerBiDashboard"));
            Assert.IsFalse(ok.IsError == true, Text(ok));
            Assert.IsTrue(deleted);
        }
        finally
        {
            if (System.IO.Directory.Exists(tempDir)) System.IO.Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void ManageEntityKey_Delete_RequiresElicitation()
    {
        using var fake = new FakeSdkClient();
        var deleted = false;
        var entityMeta = TestMetadata.Entity("account", "Account");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(entityMeta,
            new[] { new EntityKeyMetadata { LogicalName = "dev_code_key", KeyAttributes = new[] { "accountnumber" } } });
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            DeleteEntityKeyRequest => MarkDeleted(),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        OrganizationResponse MarkDeleted() { deleted = true; return new OrganizationResponse(); }

        var conn = MakeBundle(fake);
        var unsupported = ManageEntityKeyTool.Run(conn, "delete", "account", "dev_code_key", null, McpPayload.From(null), CancellationToken.None, null);
        Assert.IsFalse(unsupported.IsError == true, Text(unsupported));
        StringAssert.StartsWith(Text(unsupported), "[Blocked] ");
        Assert.IsFalse(unsupported.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.IsFalse(deleted);

        var ok = ManageEntityKeyTool.Run(conn, "delete", "account", "dev_code_key", null, McpPayload.From(null), CancellationToken.None, Accept("confirmDeleteAlternateKey"));
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.IsTrue(deleted);
    }

    [TestMethod]
    [DataRow("powerbidashboard", "delete")]
    [DataRow("powerbidashboard", "update")]
    [DataRow("mobileofflineprofile", "update")]
    [DataRow("mobileofflineprofileitem", "delete")]
    public void ProtectedSystemTables_BlocksPhase2SystemTables(string table, string action)
    {
        var block = ProtectedSystemTables.CheckRecordMutation(table, action);
        Assert.IsNotNull(block);
        StringAssert.Contains(block.Value.Message, table);
    }

    [TestMethod]
    [DataRow("solution")]
    [DataRow("role")]
    [DataRow("theme")]
    [DataRow("savedquery")]
    [DataRow("powerbidashboard")]
    public async Task BulkDelete_And_BulkDeleteJob_BlockProtectedSystemTables(string systemTable)
    {
        using var fake = new FakeSdkClient();
        var conn = MakeBundle(fake, bypass: true);

        var ids = JsonSerializer.SerializeToElement(new[] { Guid.NewGuid().ToString("D") });
        var bulkDel = await BulkRecordDelete.RunAsync(conn, null, systemTable, ids, null,
            JsonSerializer.SerializeToElement(false), CancellationToken.None);
        Assert.IsTrue(bulkDel.IsError == true, Text(bulkDel));
        StringAssert.Contains(Text(bulkDel), systemTable);

        var bulkJob = await BulkDeleteJob.SubmitAsync(conn, systemTable, null, null, false, false, null, CancellationToken.None);
        Assert.IsTrue(bulkJob.IsError == true, Text(bulkJob));
        StringAssert.Contains(Text(bulkJob), systemTable);
    }

    [TestMethod]
    public async Task BulkDeleteJob_OuterJoinConditionStillRequiresFullTableConfirmation()
    {
        using var fake = new FakeSdkClient();
        var meta = TestMetadata.Entity("account", "Account");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(meta, "accountid");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(meta, "name");
        var submitted = false;

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            FetchXmlToQueryExpressionRequest => new FetchXmlToQueryExpressionResponse { Results = { ["Query"] = new QueryExpression("account") } },
            BulkDeleteRequest => MarkSubmitted(),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new[] { new Entity("account", Guid.NewGuid()) { ["name"] = "Outer Row" } })
        {
            TotalRecordCount = 1
        };

        OrganizationResponse MarkSubmitted() { submitted = true; return new BulkDeleteResponse { Results = { ["JobId"] = Guid.NewGuid() } }; }

        const string outerJoinFetch = """
            <fetch>
              <entity name="account">
                <link-entity name="contact" from="parentcustomerid" to="accountid" link-type="outer">
                  <filter><condition attribute="lastname" operator="eq" value="Smith" /></filter>
                </link-entity>
              </entity>
            </fetch>
            """;

        var conn = MakeBundle(fake);
        // Without confirmTableName, outer-join-only filter must be treated as full-table delete and blocked
        var rejected = await BulkDeleteJob.SubmitAsync(conn, "account", outerJoinFetch, null, false, false,
            Accept("confirmDeleteJob"), CancellationToken.None);
        Assert.IsFalse(rejected.IsError == true, Text(rejected));
        StringAssert.StartsWith(Text(rejected), "[Blocked] ");
        Assert.IsFalse(rejected.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.IsFalse(submitted);

        // With exact confirmTableName, succeeds
        var accepted = await BulkDeleteJob.SubmitAsync(conn, "account", outerJoinFetch, null, false, false,
            Accept("confirmDeleteJob", "confirmTableName", "account"), CancellationToken.None);
        Assert.IsFalse(accepted.IsError == true, Text(accepted));
        Assert.IsTrue(submitted);
    }
}
