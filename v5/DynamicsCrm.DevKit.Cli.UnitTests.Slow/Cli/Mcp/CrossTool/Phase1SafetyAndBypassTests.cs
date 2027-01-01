#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Shared.Services;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Models;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Phase1SafetyAndBypassTests
{
    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    [TestMethod]
    public async Task InteractiveConfirmation_BypassOnlyAppliesWhenClientDoesNotSupportElicitation()
    {
        // Client does NOT support Elicitation (askUser == null), bypass == false -> Unsupported
        var unsupported = await InteractiveConfirmation.RequestAsync(
            askUser: null,
            message: "Delete record?",
            field: "confirm",
            title: "Confirm",
            cancellationToken: CancellationToken.None,
            bypassWhenUnsupported: false);
        Assert.AreEqual(ConfirmationDecision.Unsupported, unsupported.Decision);

        // Client does NOT support Elicitation (askUser == null), bypass == true -> Accepted
        var bypassed = await InteractiveConfirmation.RequestAsync(
            askUser: null,
            message: "Delete record?",
            field: "confirm",
            title: "Confirm",
            cancellationToken: CancellationToken.None,
            bypassWhenUnsupported: true);
        Assert.AreEqual(ConfirmationDecision.Accepted, bypassed.Decision);

        // Client SUPPORTS Elicitation (askUser != null), bypass == true -> bypass is IGNORED, decline is respected
        var declined = await InteractiveConfirmation.RequestAsync(
            askUser: (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }),
            message: "Delete record?",
            field: "confirm",
            title: "Confirm",
            cancellationToken: CancellationToken.None,
            bypassWhenUnsupported: true);
        Assert.AreEqual(ConfirmationDecision.Declined, declined.Decision);

        // Client SUPPORTS Elicitation (askUser != null), bypass == true, accept with false -> Unavailable (NOT bypassed)
        var unconfirmed = await InteractiveConfirmation.RequestAsync(
            askUser: (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement> { ["confirm"] = JsonDocument.Parse("false").RootElement }
            }),
            message: "Delete record?",
            field: "confirm",
            title: "Confirm",
            cancellationToken: CancellationToken.None,
            bypassWhenUnsupported: true);
        Assert.AreEqual(ConfirmationDecision.Unavailable, unconfirmed.Decision);
    }

    [TestMethod]
    public void McpConnectionSnapshot_ParsesBypassElicitationFlagPerEnvironment()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DEVKIT_1_URL"] = "https://dev.crm.dynamics.com",
            ["DEVKIT_1_AUTH_TYPE"] = "Interactive",
            ["DEVKIT_1_BYPASS_ELICITATION"] = "true",
            ["DEVKIT_2_URL"] = "https://prod.crm.dynamics.com",
            ["DEVKIT_2_AUTH_TYPE"] = "Interactive"
        };
        var snapshot = new McpConnectionSnapshot(values, selector: "1", filePath: "test.env");

        Assert.IsTrue(snapshot.BypassElicitation("1", false));
        Assert.IsFalse(snapshot.BypassElicitation("2", false));

        var devArgs = snapshot.CreateGroupArgs("1", false);
        var prodArgs = snapshot.CreateGroupArgs("2", false);
        Assert.IsTrue(devArgs.BypassElicitation);
        Assert.IsFalse(prodArgs.BypassElicitation);
    }

    [TestMethod]
    public void McpStartupConfiguration_BypassElicitationOptionSelectsArgsOnlyMode()
    {
        var settings = new McpCommandArgs
        {
            BypassElicitation = true,
            Url = "https://dev.crm.dynamics.com",
            AuthType = "Interactive"
        };
        var snapshot = McpStartupConfiguration.Resolve(settings);
        StringAssert.Contains(settings.ResolvedConnectionSource, "args-only");
        Assert.IsTrue(settings.BypassElicitation);
    }

    [TestMethod]
    public async Task PersonalOptionsRequireDedicatedToolForRecordAndBulkWrites()
    {
        using var fake = new FakeSdkClient();
        var table = TestMetadata.Entity("usersettings", "User Settings", TestMetadata.String("dateseparator", "Date Separator"));
        var currency = TestMetadata.Entity("transactioncurrency", "Currency");
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { table, currency } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = table } },
            _ => throw new InvalidOperationException(request.RequestName)
        };
        var options = new McpDryRunOptions { DryRun = false };
        var context = new McpExecutionContext(false);
        var record = new ManageRecordTool(fake.Client, options, context);
        var id = Guid.NewGuid().ToString();
        foreach (var action in new[] { "create", "update", "delete" })
        {
            var result = record.manage_record(action: action, entity_name: "User Settings",
                record_id: action == "create" ? "" : id, fields_json: """{"dateseparator":"."}""");
            StringAssert.Contains(Text(result), "manage_admin(resource='user_setting')");
        }
        foreach (var action in new[] { "associate", "disassociate" })
        {
            var result = record.manage_record(action: action, entity_name: "Currency", record_id: id,
                related_entity_name: "User Settings", related_record_id: Guid.NewGuid().ToString(), relationship_name: "currency_settings");
            StringAssert.Contains(Text(result), "manage_admin(resource='user_setting')");
        }
        var bulk = await new UpsertRecordsTool(fake.Client, options, context)
            .upsert_records("usersettings", """[{"dateseparator":"."}]""");
        StringAssert.Contains(Text(bulk), "manage_admin(resource='user_setting')");
    }

    [TestMethod]
    [DataRow("organization", "update")]
    [DataRow("organization", "delete")]
    [DataRow("solution", "delete")]
    [DataRow("theme", "create")]
    [DataRow("userquery", "delete")]
    [DataRow("systemform", "update")]
    [DataRow("role", "delete")]
    [DataRow("webresource", "update")]
    [DataRow("customapi", "delete")]
    [DataRow("recyclebinconfig", "update")]
    [DataRow("connectionreference", "update")]
    [DataRow("connectionreference", "delete")]
    [DataRow("workflow", "update")]
    [DataRow("workflow", "delete")]
    public void ProtectedSystemTables_BlocksRecordMutation(string table, string action)
    {
        var block = ProtectedSystemTables.CheckRecordMutation(table, action);
        Assert.IsNotNull(block, $"Expected '{action}' on '{table}' to be blocked.");
        StringAssert.Contains(block.Value.Message, table);
    }

    [TestMethod]
    [DataRow("sdkmessageprocessingstep", "delete")]
    [DataRow("plugintype", "delete")]
    public void ProtectedSystemTables_PluginTypeAndStep_HintMentionsUnregisterTrue(string table, string action)
    {
        var block = ProtectedSystemTables.CheckRecordMutation(table, action);
        Assert.IsNotNull(block);
        Assert.AreEqual(
            "To unregister or rename a plugin type/step via DevKit CLI, set Unregister = true in [CrmPluginRegistration(...)] and run 'devkit server', or manage it via Plugin Registration Tool / Power Apps UI.",
            block.Value.Hint);
    }

    [TestMethod]
    [DataRow("connectionreference")]
    [DataRow("workflow")]
    public void ProtectedSystemTables_AllowsCreateForSupportedSolutionComponentRecords(string table)
    {
        Assert.IsNull(ProtectedSystemTables.CheckRecordMutation(table, "create"));
        Assert.IsNotNull(ProtectedSystemTables.CheckRecordMutation(table, "upsert"));
    }

    [TestMethod]
    [DataRow("organizations(00000000-0000-0000-0000-000000000001)")]
    [DataRow("themes(00000000-0000-0000-0000-000000000001)")]
    [DataRow("savedqueryvisualizations(00000000-0000-0000-0000-000000000001)")]
    [DataRow("fieldsecurityprofiles(00000000-0000-0000-0000-000000000001)")]
    [DataRow("fieldpermissions(00000000-0000-0000-0000-000000000001)")]
    [DataRow("recyclebinconfigs(00000000-0000-0000-0000-000000000001)")]
    [DataRow("appactions(00000000-0000-0000-0000-000000000001)")]
    [DataRow("appactionrules(00000000-0000-0000-0000-000000000001)")]
    public void ExecuteWebApi_BlocksNewlyProtectedSystemEndpoints(string url)
    {
        var webApi = A.Fake<IWebApiExecutor>();
        var connInfo = A.Fake<IMcpConnectionInfo>();
        var tool = new ExecuteWebApiTool(webApi, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), connInfo);
        var result = tool.execute_webapi("PATCH", url, "{\"name\":\"x\"}");
        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "not allowed via execute_webapi");
    }

    [TestMethod]
    public void ManageRecord_Delete_RequiresElicitationAndRespectsBypassWhenUnsupported()
    {
        using var fake = new FakeSdkClient();
        var deletedCount = 0;
        var entity = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"));
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entity } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entity } },
            DeleteRequest => ReturnDelete(),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnDelete = (_, _) => deletedCount++;

        OrganizationResponse ReturnDelete()
        {
            deletedCount++;
            return new DeleteResponse();
        }

        var id = Guid.NewGuid().ToString("D");

        // 1. No Elicitation + Bypass=false -> Blocked (IsError=false, executed=false) with AntiWorkaroundHint, no delete
        var strictTool = new ManageRecordTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false, bypassElicitation: false));
        var unsupported = strictTool.manage_record(action: "delete", entity_name: "account", record_id: id);
        Assert.IsFalse(unsupported.IsError == true, Text(unsupported));
        StringAssert.StartsWith(Text(unsupported), "[Blocked] ");
        StringAssert.Contains(Text(unsupported), "DO NOT attempt to perform this action using another tool");
        Assert.AreEqual("confirmation_unavailable", unsupported.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(unsupported.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.AreEqual("safety_guard_elicitation_unavailable", unsupported.StructuredContent!.Value.GetProperty("reason").GetString());
        Assert.AreEqual(0, deletedCount);

        // 2. Elicitation declined -> Blocked (IsError=false, executed=false), no delete
        strictTool.AskUser = (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });
        var declined = strictTool.manage_record(action: "delete", entity_name: "account", record_id: id);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        StringAssert.StartsWith(Text(declined), "[Blocked] ");
        Assert.AreEqual("confirmation_declined", declined.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(declined.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.AreEqual("safety_guard_elicitation_declined", declined.StructuredContent!.Value.GetProperty("reason").GetString());
        Assert.AreEqual(0, deletedCount);

        // 2b. Elicitation timed out (TaskCanceledException) -> Blocked (IsError=false, confirmation_timeout), no delete
        strictTool.AskUser = (_, _) => Task.FromException<ElicitResult>(new TaskCanceledException("Timed out"));
        var timedOut = strictTool.manage_record(action: "delete", entity_name: "account", record_id: id);
        Assert.IsFalse(timedOut.IsError == true, Text(timedOut));
        StringAssert.StartsWith(Text(timedOut), "[Blocked] ");
        Assert.AreEqual("confirmation_timeout", timedOut.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(timedOut.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.AreEqual("safety_guard_elicitation_timeout", timedOut.StructuredContent!.Value.GetProperty("reason").GetString());
        Assert.AreEqual("timeout", timedOut.StructuredContent!.Value.GetProperty("elicitation").GetProperty("rawOutcome").GetString());
        Assert.AreEqual(0, deletedCount);

        // 3. No Elicitation + Bypass=true -> Deleted
        var bypassTool = new ManageRecordTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false, bypassElicitation: true));
        var deleted = bypassTool.manage_record(action: "delete", entity_name: "account", record_id: id);
        Assert.IsFalse(deleted.IsError == true, Text(deleted));
        Assert.AreEqual(1, deletedCount);
    }

    [TestMethod]
    public void ExecuteWebApi_Delete_RequiresElicitationAndRespectsBypassWhenUnsupported()
    {
        var webApi = A.Fake<IWebApiExecutor>();
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => webApi.ExecuteWebRequest(A<HttpMethod>._, A<string>._, A<string>._,
                A<Dictionary<string, List<string>>>._, A<string>._, A<CancellationToken>._))
            .Returns(new HttpResponseMessage(HttpStatusCode.NoContent));

        using var fake = new FakeSdkClient();
        var account = TestMetadata.Entity("account", "Account");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.EntitySetName))!.SetValue(account, "accounts");
        fake.OnExecute = req => req is RetrieveAllEntitiesRequest
            ? new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { account } } }
            : throw new InvalidOperationException(req.RequestName);

        const string url = "accounts(00000000-0000-0000-0000-000000000001)";

        // 1. No Elicitation + Bypass=false -> Blocked (IsError=false) with AntiWorkaroundHint
        var strictTool = new ExecuteWebApiTool(webApi, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false, bypassElicitation: false), connInfo)
        {
            OrgService = fake.Client
        };
        var unsupported = strictTool.execute_webapi("DELETE", url);
        Assert.IsFalse(unsupported.IsError == true, Text(unsupported));
        StringAssert.StartsWith(Text(unsupported), "[Blocked] ");
        StringAssert.Contains(Text(unsupported), "DO NOT attempt to perform this action using another tool");
        Assert.IsFalse(unsupported.StructuredContent!.Value.GetProperty("executed").GetBoolean());

        // 2. Elicitation declined -> Blocked (IsError=false)
        strictTool.AskUser = (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });
        var declined = strictTool.execute_webapi("DELETE", url);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        StringAssert.StartsWith(Text(declined), "[Blocked] ");
        Assert.AreEqual("confirmation_declined", declined.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual("Not confirmed", declined.StructuredContent!.Value.GetProperty("statusText").GetString());

        // 3. No Elicitation + Bypass=true -> Succeeds
        var bypassTool = new ExecuteWebApiTool(webApi, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false, bypassElicitation: true), connInfo)
        {
            OrgService = fake.Client
        };
        var ok = bypassTool.execute_webapi("DELETE", url);
        Assert.IsFalse(ok.IsError == true, Text(ok));
        A.CallTo(() => webApi.ExecuteWebRequest(HttpMethod.Delete, url, A<string>._, A<Dictionary<string, List<string>>>._, A<string>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }
}
