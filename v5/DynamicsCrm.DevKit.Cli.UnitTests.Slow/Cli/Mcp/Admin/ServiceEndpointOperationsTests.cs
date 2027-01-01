#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

/// <summary>
/// DEVKIT-INTEGRATION-001 (L574.1) unit tests for <see cref="ServiceEndpointOperations"/>:
/// supported contracts (Queue 2/6, Topic 5, Event Hub 7, Webhook 8), URL/config validation,
/// secret redaction across list/detail/register/dry-run/errors, no TriggerServiceEndpointCheck,
/// dependent step checks &amp; guarded unregister (E1 + S1), update guards, permission checks,
/// and ProtectedSystemTables enforcement.
/// </summary>
[TestClass]
public sealed class ServiceEndpointOperationsTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = true)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    private static JsonElement Struct(CallToolResult r) =>
        JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static string FullOutput(CallToolResult r) =>
        Text(r) + "\n" + (r.StructuredContent?.GetRawText() ?? "");

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> DeclineHandler() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptHandler(string field) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [field] = JsonDocument.Parse("true").RootElement
            }
        });

    private static void SetupSysAdmin(FakeSdkClient fake, List<string>? executedRequests = null)
    {
        fake.OnExecute = req =>
        {
            executedRequests?.Add(req.RequestName);
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
    }

    [TestMethod]
    public async Task Register_AllSupportedContracts_Succeeds_RedactsSecrets_AndNeverTriggersLiveCheck()
    {
        using var fake = new FakeSdkClient();
        var created = new List<Entity>();
        var executedRequests = new List<string>();
        SetupSysAdmin(fake, executedRequests);
        fake.OnCreate = e =>
        {
            created.Add(e);
            return Guid.NewGuid();
        };

        var bundle = MakeBundle(fake);

        // 1. Service Bus Queue (Contract=2) with SASKey
        const string queueSecret = "QUEUE_SUPER_SECRET_SAS_KEY_991";
        var queueRes = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Orders Queue",
                ["contract"] = "queue",
                ["namespace_address"] = "sb://contoso-sb.servicebus.windows.net/",
                ["path"] = "orders-queue",
                ["auth_type"] = "sas_key",
                ["sas_key_name"] = "SendPolicy",
                ["sas_key"] = queueSecret,
                ["message_format"] = "json"
            }), null, CancellationToken.None);
        Assert.IsFalse(queueRes.IsError == true, Text(queueRes));
        Assert.IsFalse(FullOutput(queueRes).Contains(queueSecret, StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(2, created[0].GetAttributeValue<OptionSetValue>("contract").Value);
        Assert.AreEqual(2, created[0].GetAttributeValue<OptionSetValue>("authtype").Value);
        Assert.AreEqual("orders-queue", created[0]["path"]);

        // 2. Persistent Queue (Contract=6) with ManagedIdentity (no secret required)
        var pQueueRes = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Persistent Orders Queue",
                ["contract"] = "persistent_queue",
                ["namespace_address"] = "https://contoso-sb.servicebus.windows.net/",
                ["path"] = "orders-persistent",
                ["auth_type"] = "managed_identity"
            }), null, CancellationToken.None);
        Assert.IsFalse(pQueueRes.IsError == true, Text(pQueueRes));
        Assert.AreEqual(6, created[1].GetAttributeValue<OptionSetValue>("contract").Value);
        Assert.AreEqual(8, created[1].GetAttributeValue<OptionSetValue>("authtype").Value);

        // 3. Service Bus Topic (Contract=5) with SASToken
        const string topicToken = "SharedAccessSignature sr=sb://contoso&sig=TOPIC_SECRET_772";
        var topicRes = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Events Topic",
                ["contract"] = "topic",
                ["namespace_address"] = "sb://contoso-sb.servicebus.windows.net/",
                ["path"] = "crm-events",
                ["auth_type"] = "sas_token",
                ["auth_value"] = topicToken
            }), null, CancellationToken.None);
        Assert.IsFalse(topicRes.IsError == true, Text(topicRes));
        Assert.IsFalse(FullOutput(topicRes).Contains("TOPIC_SECRET_772", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(5, created[2].GetAttributeValue<OptionSetValue>("contract").Value);
        Assert.AreEqual(topicToken, created[2]["sastoken"]);

        // 4. Event Hub (Contract=7) with SASKey
        const string ehSecret = "EVENTHUB_SECRET_KEY_883";
        var ehRes = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Telemetry Hub",
                ["contract"] = "event_hub",
                ["namespace_address"] = "sb://contoso-eh.servicebus.windows.net/",
                ["path"] = "crm-telemetry",
                ["auth_type"] = "sas_key",
                ["sas_key_name"] = "TelemetrySend",
                ["sas_key"] = ehSecret
            }), null, CancellationToken.None);
        Assert.IsFalse(ehRes.IsError == true, Text(ehRes));
        Assert.IsFalse(FullOutput(ehRes).Contains(ehSecret, StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(7, created[3].GetAttributeValue<OptionSetValue>("contract").Value);

        // 5. Webhook (Contract=8) with WebhookKey
        const string webhookSecret = "WEBHOOK_TOP_SECRET_TOKEN_444";
        var webhookRes = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Order Webhook",
                ["contract"] = "webhook",
                ["url"] = "https://hooks.contoso.com/api/orders",
                ["auth_type"] = "webhook_key",
                ["auth_value"] = webhookSecret
            }), null, CancellationToken.None);
        Assert.IsFalse(webhookRes.IsError == true, Text(webhookRes));
        Assert.IsFalse(FullOutput(webhookRes).Contains(webhookSecret, StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(8, created[4].GetAttributeValue<OptionSetValue>("contract").Value);
        Assert.AreEqual(4, created[4].GetAttributeValue<OptionSetValue>("authtype").Value);
        Assert.AreEqual("https://hooks.contoso.com/api/orders", created[4]["url"]);
        Assert.AreEqual(false, Struct(webhookRes).GetProperty("liveEventSent").GetBoolean());

        // Never calls TriggerServiceEndpointCheck
        Assert.IsFalse(executedRequests.Any(r => r.Contains("TriggerServiceEndpointCheck", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(5, created.Count);
    }

    [TestMethod]
    public async Task Register_RejectsInvalidUrl_MissingConfig_AndUnsupportedContract10_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        var bundle = MakeBundle(fake);

        // Unsupported Contract 10 (Managed Data Lake)
        var contract10 = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Data Lake",
                ["contract"] = "10",
                ["namespace_address"] = "https://lake.dfs.core.windows.net/",
                ["path"] = "crm",
                ["auth_type"] = "managed_identity"
            }), null, CancellationToken.None);
        Assert.IsTrue(contract10.IsError == true);
        StringAssert.Contains(Text(contract10), "Unsupported");

        // Non-HTTPS webhook URL
        var httpWebhook = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Insecure Hook",
                ["contract"] = "webhook",
                ["url"] = "http://hooks.contoso.com/events",
                ["auth_type"] = "webhook_key",
                ["auth_value"] = "SECRET_HTTP_KEY"
            }), null, CancellationToken.None);
        Assert.IsTrue(httpWebhook.IsError == true);
        StringAssert.Contains(Text(httpWebhook), "HTTPS");
        Assert.IsFalse(FullOutput(httpWebhook).Contains("SECRET_HTTP_KEY", StringComparison.OrdinalIgnoreCase));

        // Malformed URL
        var badUrl = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Malformed Hook",
                ["contract"] = "webhook",
                ["url"] = "not-a-valid-uri",
                ["auth_type"] = "webhook_key",
                ["auth_value"] = "SECRET_BAD_URL"
            }), null, CancellationToken.None);
        Assert.IsTrue(badUrl.IsError == true);

        // Webhook with missing auth_value
        var missingSecret = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "No Auth Hook",
                ["contract"] = "webhook",
                ["url"] = "https://hooks.contoso.com/events",
                ["auth_type"] = "webhook_key"
            }), null, CancellationToken.None);
        Assert.IsTrue(missingSecret.IsError == true);
        StringAssert.Contains(Text(missingSecret), "auth_value");

        // Webhook with invalid auth_type (sas_key is for Service Bus, not Webhook)
        var wrongAuth = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Wrong Auth Hook",
                ["contract"] = "webhook",
                ["url"] = "https://hooks.contoso.com/events",
                ["auth_type"] = "sas_key",
                ["sas_key_name"] = "k",
                ["sas_key"] = "SECRET_WRONG_AUTH"
            }), null, CancellationToken.None);
        Assert.IsTrue(wrongAuth.IsError == true);
        Assert.IsFalse(FullOutput(wrongAuth).Contains("SECRET_WRONG_AUTH", StringComparison.OrdinalIgnoreCase));

        // Service Bus Queue missing path
        var missingPath = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "No Path Queue",
                ["contract"] = "queue",
                ["namespace_address"] = "sb://contoso.servicebus.windows.net/",
                ["auth_type"] = "sas_key",
                ["sas_key_name"] = "Send",
                ["sas_key"] = "SECRET_NO_PATH"
            }), null, CancellationToken.None);
        Assert.IsTrue(missingPath.IsError == true);
        StringAssert.Contains(Text(missingPath), "path");

        // Service Bus Event Hub missing namespace_address
        var missingNs = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "No NS Hub",
                ["contract"] = "event_hub",
                ["path"] = "hub1",
                ["auth_type"] = "managed_identity"
            }), null, CancellationToken.None);
        Assert.IsTrue(missingNs.IsError == true);
        StringAssert.Contains(Text(missingNs), "namespace_address");

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task SecretRedaction_List_Detail_DryRun_AndThrownErrors_NeverLeakSecrets()
    {
        using var fake = new FakeSdkClient();
        var endpointId = Guid.NewGuid();
        const string leakedAuthValue = "RAW_AUTH_VALUE_SECRET_XYZ";
        const string leakedSasKey = "RAW_SAS_KEY_SECRET_ABC";
        const string leakedQueryToken = "QUERY_TOKEN_SECRET_123";
        var requestedColumns = new List<ColumnSet>();

        var endpointEntity = new Entity("serviceendpoint", endpointId)
        {
            ["name"] = "Secret Webhook",
            ["contract"] = new OptionSetValue(8),
            ["url"] = $"https://hooks.contoso.com/run?code={leakedQueryToken}&env=dev",
            ["authtype"] = new OptionSetValue(4),
            ["authvalue"] = leakedAuthValue,
            ["saskey"] = leakedSasKey,
            ["ismanaged"] = false
        };

        fake.OnRetrieve = (_, _, cols) =>
        {
            requestedColumns.Add(cols);
            return endpointEntity;
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            var qe = (QueryExpression)q;
            if (qe.EntityName == "serviceendpoint")
            {
                requestedColumns.Add(qe.ColumnSet);
                return new EntityCollection([endpointEntity]);
            }
            return new EntityCollection();
        };
        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnCreate = _ => throw new InvalidOperationException($"Dataverse fault echoing {leakedAuthValue} and SharedAccessKey={leakedSasKey}");

        // 1. list — does not request secret columns and masks any secret in output
        var listRes = await ServiceEndpointOperations.RunAsync(MakeBundle(fake), "list", null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(listRes.IsError == true, Text(listRes));
        var listOut = FullOutput(listRes);
        Assert.IsFalse(listOut.Contains(leakedAuthValue, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(listOut.Contains(leakedSasKey, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(listOut.Contains(leakedQueryToken, StringComparison.OrdinalIgnoreCase));

        // 2. detail — does not request secret columns and masks any secret in output
        var detailRes = await ServiceEndpointOperations.RunAsync(MakeBundle(fake), "detail", endpointId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detailRes.IsError == true, Text(detailRes));
        var detailOut = FullOutput(detailRes);
        Assert.IsFalse(detailOut.Contains(leakedAuthValue, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(detailOut.Contains(leakedSasKey, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(detailOut.Contains(leakedQueryToken, StringComparison.OrdinalIgnoreCase));

        foreach (var cols in requestedColumns)
        {
            Assert.IsFalse(cols.AllColumns);
            Assert.IsFalse(cols.Columns.Contains("authvalue"));
            Assert.IsFalse(cols.Columns.Contains("saskey"));
            Assert.IsFalse(cols.Columns.Contains("sastoken"));
        }

        // 3. register dry-run preview — redacts secrets, 0 writes
        var dryRes = await ServiceEndpointOperations.RunAsync(MakeBundle(fake, dryRun: true), "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "DryRun Hook",
                ["contract"] = "webhook",
                ["url"] = "https://hooks.contoso.com/dry",
                ["auth_type"] = "webhook_key",
                ["auth_value"] = leakedAuthValue
            }), null, CancellationToken.None);
        Assert.IsFalse(dryRes.IsError == true, Text(dryRes));
        Assert.AreEqual("not_executed", Struct(dryRes).GetProperty("status").GetString());
        Assert.AreEqual("[REDACTED]", Struct(dryRes).GetProperty("authValue").GetString());
        Assert.IsFalse(FullOutput(dryRes).Contains(leakedAuthValue, StringComparison.OrdinalIgnoreCase));

        // 4. error message from thrown exception — strips/redacts raw secrets
        var errRes = await ServiceEndpointOperations.RunAsync(MakeBundle(fake), "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Throwing Hook",
                ["contract"] = "webhook",
                ["url"] = "https://hooks.contoso.com/err",
                ["auth_type"] = "webhook_key",
                ["auth_value"] = leakedAuthValue
            }), null, CancellationToken.None);
        Assert.IsTrue(errRes.IsError == true);
        var errOut = FullOutput(errRes);
        Assert.IsFalse(errOut.Contains(leakedAuthValue, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(errOut.Contains(leakedSasKey, StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(errOut, "[REDACTED]");
    }

    [TestMethod]
    public async Task Unregister_WebhookE1_WithDependentStepS1_Blocked_ReturnsStepIdS1_WithoutToken_ZeroDeletes()
    {
        using var fake = new FakeSdkClient();
        var e1Id = Guid.NewGuid();
        var s1Id = Guid.NewGuid();
        const string e1Token = "WEBHOOK_E1_SECRET_TOKEN_DO_NOT_PRINT";
        var deletes = 0;

        fake.OnRetrieve = (_, id, _) => new Entity("serviceendpoint", id)
        {
            ["name"] = "E1",
            ["contract"] = new OptionSetValue(8),
            ["url"] = "https://hooks.contoso.com/e1",
            ["authtype"] = new OptionSetValue(4),
            ["authvalue"] = e1Token,
            ["ismanaged"] = false
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "sdkmessageprocessingstep")
            {
                return new EntityCollection([
                    new Entity("sdkmessageprocessingstep", s1Id)
                    {
                        ["name"] = "S1: Account Create to E1",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(1),
                        ["statecode"] = new OptionSetValue(0),
                        ["eventhandler"] = new EntityReference("serviceendpoint", e1Id)
                    }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnDelete = (_, _) => { deletes++; };

        var res = await ServiceEndpointOperations.RunAsync(
            MakeBundle(fake),
            "unregister",
            e1Id.ToString("D"),
            McpPayload.From(null),
            null,
            CancellationToken.None);

        Assert.IsTrue(res.IsError == true);
        Assert.AreEqual(0, deletes);

        var output = FullOutput(res);
        StringAssert.Contains(output, s1Id.ToString("D"));
        StringAssert.Contains(output, "S1: Account Create to E1");
        Assert.IsFalse(output.Contains(e1Token, StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual("blocked_dependent_steps", Struct(res).GetProperty("details").GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task Unregister_WithRemoveStepsTrue_DryRun_Cancel_AndConfirmed_DeletesS1ThenE1()
    {
        using var fake = new FakeSdkClient();
        var e1Id = Guid.NewGuid();
        var s1Id = Guid.NewGuid();
        var deletedOrder = new List<(string Entity, Guid Id)>();

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) => new Entity("serviceendpoint", id)
        {
            ["name"] = "E1",
            ["contract"] = new OptionSetValue(8),
            ["url"] = "https://hooks.contoso.com/e1",
            ["authtype"] = new OptionSetValue(4),
            ["ismanaged"] = false
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            var qe = (QueryExpression)q;
            if (qe.EntityName == "sdkmessageprocessingstep")
            {
                return new EntityCollection([
                    new Entity("sdkmessageprocessingstep", s1Id)
                    {
                        ["name"] = "S1",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(1),
                        ["statecode"] = new OptionSetValue(0)
                    }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnDelete = (entity, id) => deletedOrder.Add((entity, id));

        var payload = McpPayload.From(new JsonObject { ["remove_steps"] = true });

        // 1. Dry-run preview -> 0 deletes
        var dry = await ServiceEndpointOperations.RunAsync(MakeBundle(fake, dryRun: true), "unregister", e1Id.ToString("D"), payload, null, CancellationToken.None);
        Assert.IsFalse(dry.IsError == true, Text(dry));
        Assert.AreEqual("not_executed", Struct(dry).GetProperty("status").GetString());
        Assert.AreEqual(1, Struct(dry).GetProperty("dependentStepCount").GetInt32());
        Assert.AreEqual(0, deletedOrder.Count);

        // 2. Confirmation declined -> 0 deletes
        var declined = await ServiceEndpointOperations.RunAsync(MakeBundle(fake, bypass: false), "unregister", e1Id.ToString("D"), payload, DeclineHandler(), CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(declined).GetProperty("status").GetString());
        Assert.AreEqual(0, deletedOrder.Count);

        // 3. Confirmation accepted -> deletes S1 first, then E1
        string? capturedPrompt = null;
        var ok = await ServiceEndpointOperations.RunAsync(
            MakeBundle(fake, bypass: false),
            "unregister",
            e1Id.ToString("D"),
            payload,
            (req, _) =>
            {
                capturedPrompt = req.Message;
                return Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        [ServiceEndpointOperations.ConfirmUnregisterWithStepsField] = JsonDocument.Parse("true").RootElement
                    }
                });
            },
            CancellationToken.None);

        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.IsNotNull(capturedPrompt);
        StringAssert.Contains(capturedPrompt, s1Id.ToString("D"));
        Assert.AreEqual(2, deletedOrder.Count);
        Assert.AreEqual(("sdkmessageprocessingstep", s1Id), deletedOrder[0]);
        Assert.AreEqual(("serviceendpoint", e1Id), deletedOrder[1]);
    }

    [TestMethod]
    public async Task CheckSteps_ReturnsDependentStepDetails_WithoutSecrets()
    {
        using var fake = new FakeSdkClient();
        var e1Id = Guid.NewGuid();
        var s1Id = Guid.NewGuid();
        const string secretVal = "CHECK_STEPS_SECRET_TOKEN";
        ColumnSet? stepCols = null;

        fake.OnRetrieve = (_, id, _) => new Entity("serviceendpoint", id)
        {
            ["name"] = "Order Webhook",
            ["contract"] = new OptionSetValue(8),
            ["authvalue"] = secretVal
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "sdkmessageprocessingstep")
            {
                stepCols = qe.ColumnSet;
                return new EntityCollection([
                    new Entity("sdkmessageprocessingstep", s1Id)
                    {
                        ["name"] = "Account PostCreate Webhook",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(1),
                        ["statecode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["sdkmessageid"] = new EntityReference("sdkmessage", Guid.NewGuid()) { Name = "Create" }
                    }
                ]);
            }
            return new EntityCollection();
        };

        var res = await ServiceEndpointOperations.RunAsync(MakeBundle(fake), "check_steps", e1Id.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(res.IsError == true, Text(res));
        Assert.IsNotNull(stepCols);
        Assert.IsFalse(stepCols.Columns.Contains("configuration"));
        Assert.IsFalse(stepCols.Columns.Contains("secureconfig"));

        var json = Struct(res);
        Assert.AreEqual(1, json.GetProperty("dependentStepCount").GetInt32());
        Assert.IsFalse(json.GetProperty("canUnregisterDirectly").GetBoolean());
        var step = json.GetProperty("dependentSteps")[0];
        Assert.AreEqual(s1Id.ToString("D"), step.GetProperty("stepId").GetString());
        Assert.AreEqual("PostOperation", step.GetProperty("stage").GetString());
        Assert.AreEqual("Async", step.GetProperty("mode").GetString());
        Assert.AreEqual("Enabled", step.GetProperty("state").GetString());
        Assert.IsFalse(FullOutput(res).Contains(secretVal, StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task Update_BlocksManagedAndUnsupportedContract_AndRedactsSecrets()
    {
        using var fake = new FakeSdkClient();
        var managedId = Guid.NewGuid();
        var dataLakeId = Guid.NewGuid();
        var webhookId = Guid.NewGuid();
        var updated = new List<Entity>();

        SetupSysAdmin(fake);
        fake.OnRetrieve = (_, id, _) =>
        {
            if (id == managedId)
                return new Entity("serviceendpoint", id) { ["name"] = "Managed Hook", ["contract"] = new OptionSetValue(8), ["ismanaged"] = true };
            if (id == dataLakeId)
                return new Entity("serviceendpoint", id) { ["name"] = "Managed Data Lake", ["contract"] = new OptionSetValue(10), ["ismanaged"] = false };
            return new Entity("serviceendpoint", id)
            {
                ["name"] = "My Webhook",
                ["contract"] = new OptionSetValue(8),
                ["url"] = "https://hooks.contoso.com/v1",
                ["authtype"] = new OptionSetValue(4),
                ["ismanaged"] = false
            };
        };
        fake.OnUpdate = e => updated.Add(e);

        var bundle = MakeBundle(fake);

        // Managed endpoint blocked
        var managedRes = await ServiceEndpointOperations.RunAsync(bundle, "update", managedId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "new" }), null, CancellationToken.None);
        Assert.IsTrue(managedRes.IsError == true);
        StringAssert.Contains(Text(managedRes), "managed");

        // Unsupported contract 10 blocked
        var dlRes = await ServiceEndpointOperations.RunAsync(bundle, "update", dataLakeId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "new" }), null, CancellationToken.None);
        Assert.IsTrue(dlRes.IsError == true);
        StringAssert.Contains(Text(dlRes), "unsupported");

        // Valid update with new secret -> writes update, redacts secret
        const string rotatedSecret = "ROTATED_WEBHOOK_SECRET_555";
        var okRes = await ServiceEndpointOperations.RunAsync(bundle, "update", webhookId.ToString("D"),
            McpPayload.From(new JsonObject
            {
                ["url"] = "https://hooks.contoso.com/v2",
                ["auth_value"] = rotatedSecret
            }), null, CancellationToken.None);
        Assert.IsFalse(okRes.IsError == true, Text(okRes));
        Assert.AreEqual(1, updated.Count);
        Assert.AreEqual("https://hooks.contoso.com/v2", updated[0]["url"]);
        Assert.AreEqual(rotatedSecret, updated[0]["authvalue"]);
        Assert.IsFalse(FullOutput(okRes).Contains(rotatedSecret, StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual("[REDACTED]", Struct(okRes).GetProperty("authValue").GetString());
    }

    [TestMethod]
    public async Task MissingPermission_BlocksRegisterUpdateAndUnregister_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var endpointId = Guid.NewGuid();
        var writes = 0;

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) => new Entity("serviceendpoint", id)
        {
            ["name"] = "Existing Hook",
            ["contract"] = new OptionSetValue(8),
            ["url"] = "https://hooks.contoso.com/v1",
            ["authtype"] = new OptionSetValue(4),
            ["ismanaged"] = false
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "Basic User" }]);
            return new EntityCollection();
        };
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };

        var bundle = MakeBundle(fake);

        var reg = await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Hook",
                ["contract"] = "webhook",
                ["url"] = "https://hooks.contoso.com/hook",
                ["auth_type"] = "webhook_key",
                ["auth_value"] = "SECRET_NO_PERM"
            }), null, CancellationToken.None);
        Assert.IsTrue(reg.IsError == true);
        StringAssert.Contains(Text(reg), "System Administrator");

        var upd = await ServiceEndpointOperations.RunAsync(bundle, "update", endpointId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "changed" }), null, CancellationToken.None);
        Assert.IsTrue(upd.IsError == true);
        StringAssert.Contains(Text(upd), "System Administrator");

        var del = await ServiceEndpointOperations.RunAsync(bundle, "unregister", endpointId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(del.IsError == true);
        StringAssert.Contains(Text(del), "System Administrator");

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public void ProtectedSystemTables_ServiceEndpointRemainsProtectedFromGenericCrud()
    {
        var rule = ProtectedSystemTables.MatchLogicalName("serviceendpoint");
        Assert.IsNotNull(rule);
        Assert.IsNotNull(ProtectedSystemTables.CheckRecordMutation("serviceendpoint", "create"));
        Assert.IsNotNull(ProtectedSystemTables.CheckRecordMutation("serviceendpoint", "update"));
        Assert.IsNotNull(ProtectedSystemTables.CheckRecordMutation("serviceendpoint", "delete"));
    }
}
