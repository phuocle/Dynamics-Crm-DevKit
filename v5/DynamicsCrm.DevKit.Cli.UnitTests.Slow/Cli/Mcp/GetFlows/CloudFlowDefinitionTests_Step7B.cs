#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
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
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetFlows;

[TestClass]
public sealed class CloudFlowDefinitionTests_Step7B
{
    private const string SecretBearer = "SECRET_BEARER_TOKEN_XYZ987";
    private const string SecretSas = "SUPER_SECRET_SAS_SIG_12345";
    private const string SecretAuthDefault = "PRIVATE_AUTH_DEFAULT_999";

    private const string ValidClientDataWithSecrets = """
        {
          "properties": {
            "connectionReferences": {
              "shared_dv": {
                "runtimeSource": "embedded",
                "connection": {
                  "connectionReferenceLogicalName": "contoso_shared_dv"
                },
                "api": {
                  "name": "shared_commondataserviceforapps"
                }
              }
            },
            "definition": {
              "parameters": {
                "$authentication": {
                  "type": "SecureObject",
                  "defaultValue": "PRIVATE_AUTH_DEFAULT_999"
                }
              },
              "triggers": {
                "manual": {
                  "type": "Request",
                  "kind": "Http",
                  "inputs": {
                    "headers": {
                      "Authorization": "Bearer SECRET_BEARER_TOKEN_XYZ987"
                    },
                    "uri": "https://prod-01.westus.logic.azure.com:443/workflows/abc/triggers/manual/paths/invoke?api-version=2016-06-01&sig=SUPER_SECRET_SAS_SIG_12345"
                  }
                }
              },
              "actions": {
                "ListAccounts": {
                  "type": "OpenApiConnection",
                  "inputs": {
                    "host": {
                      "apiId": "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps",
                      "operationId": "ListRecords",
                      "connectionName": "shared_dv"
                    }
                  }
                }
              }
            }
          }
        }
        """;

    private const string RecurrenceClientData = """
        {
          "properties": {
            "definition": {
              "triggers": {
                "Recurrence": {
                  "type": "Recurrence",
                  "recurrence": { "frequency": "Day", "interval": 1 }
                }
              },
              "actions": {
                "Compose": { "type": "Compose", "inputs": "ok" }
              }
            }
          }
        }
        """;

    // ─────────────────────────────────────────────────────────────────────────
    // L381.1 — validate_definition
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task ValidateDefinition_ValidJsonAndExistingConnectionRef_SucceedsWithoutLeakingSecretsOrWriting()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieveMultiple = query =>
        {
            Assert.IsInstanceOfType<QueryExpression>(query);
            var qe = (QueryExpression)query;
            Assert.AreEqual("connectionreference", qe.EntityName);
            return new EntityCollection([
                new Entity("connectionreference", Guid.NewGuid())
                {
                    ["connectionreferencelogicalname"] = "contoso_shared_dv"
                }
            ]);
        };

        using var conn = CreateConnection(fake, dryRun: false);
        var payload = McpPayload.From(new JsonObject { ["clientdata"] = ValidClientDataWithSecrets });

        var result = await CloudFlowAuthoringOperations.RunAsync(
            conn, "validate_definition", id: null, name: null, solutionName: null, payload);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.AreEqual(0, writes);
        var json = result.StructuredContent!.Value;
        Assert.IsTrue(json.GetProperty("valid").GetBoolean());
        Assert.IsTrue(json.GetProperty("localValidationOnly").GetBoolean());
        Assert.IsTrue(json.GetProperty("secretsRedacted").GetBoolean());
        Assert.AreEqual(1, json.GetProperty("triggerCount").GetInt32());
        Assert.AreEqual(1, json.GetProperty("actionCount").GetInt32());
        Assert.IsTrue(json.GetProperty("connectionReferencesVerifiedInDataverse").GetBoolean());
        StringAssert.Contains(json.GetProperty("validationNote").GetString(), "does NOT prove");

        AssertNoSecretsLeaked(result);
    }

    [TestMethod]
    public async Task ValidateDefinition_InvalidJson_FailsSafelyWithoutEchoingSecrets()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        using var conn = CreateConnection(fake, dryRun: false);
        var malformedWithSecret = $$"""{ "properties": { "sig": "{{SecretSas}}", "broken": """;
        var payload = McpPayload.From(new JsonObject { ["clientdata"] = malformedWithSecret });

        var result = await CloudFlowAuthoringOperations.RunAsync(
            conn, "validate_definition", id: null, name: null, solutionName: null, payload);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("invalid_json", details.GetProperty("status").GetString());
        Assert.IsFalse(details.GetProperty("valid").GetBoolean());
        AssertNoSecretsLeaked(result);
    }

    [TestMethod]
    public async Task ValidateDefinition_MissingTrigger_FailsWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        using var conn = CreateConnection(fake, dryRun: false);
        var noTriggerJson = """{"properties":{"definition":{"triggers":{},"actions":{"A":{"type":"Compose"}}}}}""";
        var payload = McpPayload.From(new JsonObject { ["clientdata"] = noTriggerJson });

        var result = await CloudFlowAuthoringOperations.RunAsync(
            conn, "validate_definition", id: null, name: null, solutionName: null, payload);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("missing_trigger", details.GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task ValidateDefinition_MissingConnectionReferenceInDataverse_FailsWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        using var conn = CreateConnection(fake, dryRun: false);
        var payload = McpPayload.From(new JsonObject { ["clientdata"] = ValidClientDataWithSecrets });

        var result = await CloudFlowAuthoringOperations.RunAsync(
            conn, "validate_definition", id: null, name: null, solutionName: null, payload);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("missing_connection_references", details.GetProperty("status").GetString());
        Assert.AreEqual("contoso_shared_dv", details.GetProperty("missingConnectionReferences")[0].GetString());
        AssertNoSecretsLeaked(result);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L381.1 — create_definition
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task CreateDefinition_ValidFlow_CreatesDraftWithoutAutoActivateAndVerifiesReadback()
    {
        using var fake = new FakeSdkClient();
        var createdId = Guid.NewGuid();
        Entity? capturedCreate = null;
        var retrieveCount = 0;

        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "connectionreference")
            {
                return new EntityCollection([
                    new Entity("connectionreference", Guid.NewGuid())
                    {
                        ["connectionreferencelogicalname"] = "contoso_shared_dv"
                    }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnCreate = entity =>
        {
            capturedCreate = entity;
            return createdId;
        };
        fake.OnRetrieve = (entityName, id, _) =>
        {
            retrieveCount++;
            Assert.AreEqual("workflow", entityName);
            Assert.AreEqual(createdId, id);
            return new Entity("workflow", createdId)
            {
                ["name"] = "My Draft Cloud Flow",
                ["category"] = new OptionSetValue(5),
                ["type"] = new OptionSetValue(1),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1),
                ["primaryentity"] = "none",
                ["versionnumber"] = 42L,
                ["clientdata"] = ValidClientDataWithSecrets,
                ["clientdataiscompressed"] = false
            };
        };

        using var conn = CreateConnection(fake, dryRun: false);
        var payload = McpPayload.From(new JsonObject
        {
            ["clientdata"] = ValidClientDataWithSecrets,
            ["description"] = "Created as draft"
        });

        var result = await CloudFlowAuthoringOperations.RunAsync(
            conn, "create_definition", id: null, name: "My Draft Cloud Flow", solutionName: null, payload);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.IsNotNull(capturedCreate);
        Assert.AreEqual("workflow", capturedCreate!.LogicalName);
        Assert.AreEqual(5, capturedCreate.GetAttributeValue<OptionSetValue>("category").Value);
        Assert.AreEqual(1, capturedCreate.GetAttributeValue<OptionSetValue>("type").Value);
        Assert.AreEqual(0, capturedCreate.GetAttributeValue<OptionSetValue>("statecode").Value);
        Assert.AreEqual(1, capturedCreate.GetAttributeValue<OptionSetValue>("statuscode").Value);
        Assert.AreEqual("none", capturedCreate.GetAttributeValue<string>("primaryentity"));
        Assert.AreEqual(1, retrieveCount);

        var json = result.StructuredContent!.Value;
        Assert.AreEqual("created_draft", json.GetProperty("status").GetString());
        Assert.AreEqual("draft", json.GetProperty("state").GetString());
        Assert.IsFalse(json.GetProperty("autoActivated").GetBoolean());
        Assert.AreEqual(createdId, json.GetProperty("id").GetGuid());
        AssertNoSecretsLeaked(result);
    }

    [TestMethod]
    public async Task CreateDefinition_DryRun_PerformsZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity("connectionreference", Guid.NewGuid())
            {
                ["connectionreferencelogicalname"] = "contoso_shared_dv"
            }
        ]);

        using var conn = CreateConnection(fake, dryRun: true);
        var payload = McpPayload.From(new JsonObject { ["clientdata"] = ValidClientDataWithSecrets });

        var result = await CloudFlowAuthoringOperations.RunAsync(
            conn, "create_definition", id: null, name: "DryRun Flow", solutionName: null, payload);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.AreEqual(0, writes);
        var json = result.StructuredContent!.Value;
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        Assert.AreEqual("draft", json.GetProperty("state").GetString());
        Assert.IsFalse(json.GetProperty("autoActivated").GetBoolean());
        AssertNoSecretsLeaked(result);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L381.1 — update_definition
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task UpdateDefinition_ExpectedVersionMismatch_BlocksWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        var writes = 0;
        fake.OnUpdate = _ => writes++;
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["name"] = "Existing Flow",
            ["category"] = new OptionSetValue(5),
            ["type"] = new OptionSetValue(1),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(1),
            ["versionnumber"] = 200L,
            ["clientdata"] = ValidClientDataWithSecrets,
            ["clientdataiscompressed"] = false
        };

        using var conn = CreateConnection(fake, dryRun: false);
        var payload = McpPayload.From(new JsonObject
        {
            ["clientdata"] = ValidClientDataWithSecrets,
            ["expected_version"] = "100"
        });

        var result = await CloudFlowAuthoringOperations.RunAsync(
            conn, "update_definition", id: flowId.ToString("D"), name: null, solutionName: null, payload);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("version_mismatch", details.GetProperty("status").GetString());
        Assert.AreEqual("100", details.GetProperty("expectedVersion").GetString());
        Assert.AreEqual("200", details.GetProperty("actualVersion").GetString());
    }

    [TestMethod]
    public async Task UpdateDefinition_ManagedFlow_BlocksWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        var writes = 0;
        fake.OnUpdate = _ => writes++;
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["name"] = "Managed Flow",
            ["category"] = new OptionSetValue(5),
            ["type"] = new OptionSetValue(1),
            ["ismanaged"] = true,
            ["statecode"] = new OptionSetValue(1),
            ["versionnumber"] = 10L
        };

        using var conn = CreateConnection(fake, dryRun: false);
        var payload = McpPayload.From(new JsonObject { ["description"] = "Should fail" });

        var result = await CloudFlowAuthoringOperations.RunAsync(
            conn, "update_definition", id: flowId.ToString("D"), name: null, solutionName: null, payload);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("blocked_managed", details.GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task UpdateDefinition_Success_SavesBackupPatchesOnlyRequestedFieldsAndVerifiesReadback()
    {
        var tempWorkspace = Path.Combine(Path.GetTempPath(), $"devkit-flow-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempWorkspace);
        try
        {
            using var fake = new FakeSdkClient();
            var flowId = Guid.NewGuid();
            var retrieveCalls = 0;
            UpdateRequest? capturedUpdate = null;

            fake.OnRetrieveMultiple = _ => new EntityCollection([
                new Entity("connectionreference", Guid.NewGuid())
                {
                    ["connectionreferencelogicalname"] = "contoso_shared_dv"
                }
            ]);
            fake.OnRetrieve = (_, id, _) =>
            {
                retrieveCalls++;
                return new Entity("workflow", id)
                {
                    ["name"] = "Existing Flow",
                    ["category"] = new OptionSetValue(5),
                    ["type"] = new OptionSetValue(1),
                    ["ismanaged"] = false,
                    ["statecode"] = new OptionSetValue(0),
                    ["statuscode"] = new OptionSetValue(1),
                    ["versionnumber"] = retrieveCalls == 1 ? 200L : 201L,
                    ["clientdata"] = ValidClientDataWithSecrets,
                    ["clientdataiscompressed"] = false
                };
            };
            fake.OnExecute = req =>
            {
                if (req is UpdateRequest ur)
                {
                    capturedUpdate = ur;
                    return new UpdateResponse();
                }
                return new OrganizationResponse();
            };

            using var conn = CreateConnection(fake, dryRun: false);
            var payload = McpPayload.From(new JsonObject
            {
                ["clientdata"] = ValidClientDataWithSecrets,
                ["expected_version"] = "200"
            });

            var result = await CloudFlowAuthoringOperations.RunAsync(
                conn,
                "update_definition",
                id: flowId.ToString("D"),
                name: null,
                solutionName: null,
                payload,
                resolveWorkspace: () => Task.FromResult<string?>(tempWorkspace));

            Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
            Assert.IsNotNull(capturedUpdate);
            Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, capturedUpdate!.ConcurrencyBehavior);
            Assert.AreEqual("200", capturedUpdate.Target.RowVersion);
            Assert.IsTrue(capturedUpdate.Target.Contains("clientdata"));
            Assert.IsFalse(capturedUpdate.Target.Contains("statecode"));
            Assert.IsFalse(capturedUpdate.Target.Contains("statuscode"));
            Assert.IsFalse(capturedUpdate.Target.Contains("name"));
            Assert.AreEqual(2, retrieveCalls);

            var json = result.StructuredContent!.Value;
            Assert.AreEqual("updated", json.GetProperty("status").GetString());
            Assert.IsFalse(json.GetProperty("autoActivated").GetBoolean());
            Assert.AreEqual("200", json.GetProperty("previousVersion").GetString());
            Assert.AreEqual("201", json.GetProperty("version").GetString());
            var backupPath = json.GetProperty("backupPath").GetString();
            Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
            Assert.IsTrue(File.Exists(backupPath!), $"Expected backup file at {backupPath}");
            AssertNoSecretsLeaked(result);
        }
        finally
        {
            if (Directory.Exists(tempWorkspace))
                Directory.Delete(tempWorkspace, recursive: true);
        }
    }

    [TestMethod]
    public async Task UpdateDefinition_DryRun_PerformsZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        var writes = 0;
        fake.OnUpdate = _ => writes++;
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["name"] = "Existing Flow",
            ["category"] = new OptionSetValue(5),
            ["type"] = new OptionSetValue(1),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(0),
            ["versionnumber"] = 200L,
            ["clientdata"] = ValidClientDataWithSecrets,
            ["clientdataiscompressed"] = false
        };

        using var conn = CreateConnection(fake, dryRun: true);
        var payload = McpPayload.From(new JsonObject
        {
            ["description"] = "Dry run description",
            ["expected_version"] = "200"
        });

        var result = await CloudFlowAuthoringOperations.RunAsync(
            conn, "update_definition", id: flowId.ToString("D"), name: null, solutionName: null, payload);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.AreEqual(0, writes);
        Assert.AreEqual("not_executed", result.StructuredContent!.Value.GetProperty("status").GetString());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L381.2 — External channel boundary, resubmit, cancel, run
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task RunControl_WithoutManagementClient_ReturnsExternalChannelRequiredWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["name"] = "Active Request Flow",
            ["category"] = new OptionSetValue(5),
            ["type"] = new OptionSetValue(1),
            ["statecode"] = new OptionSetValue(1),
            ["clientdata"] = ValidClientDataWithSecrets,
            ["clientdataiscompressed"] = false
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity("flowrun", Guid.NewGuid())
            {
                ["name"] = "run-running-1",
                ["status"] = "Running"
            }
        ]);

        using var conn = CreateConnection(fake, dryRun: false, bypassElicitation: true);

        var resubmit = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "resubmit", flowId.ToString("D"), McpPayload.From(new JsonObject { ["run_id"] = "run-1" }), managementClient: null);
        var cancel = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "cancel", flowId.ToString("D"), McpPayload.From(new JsonObject { ["run_id"] = "run-running-1" }), managementClient: null);
        var trigger = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "run", flowId.ToString("D"), McpPayload.From(null), managementClient: null);

        foreach (var res in new[] { resubmit, cancel, trigger })
        {
            Assert.IsTrue(res.IsError == true);
            var details = res.StructuredContent!.Value.GetProperty("details");
            Assert.AreEqual("external_channel_required", details.GetProperty("status").GetString());
            Assert.AreEqual(0, details.GetProperty("writesExecuted").GetInt32());
            var disallowed = details.GetProperty("disallowedPrivateApis").EnumerateArray().Select(e => e.GetString()).ToArray();
            CollectionAssert.Contains(disallowed, "CancelAllCloudFlowRuns");
            CollectionAssert.Contains(disallowed, "callPowerAutomateAPI");
        }
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Resubmit_WithAdapter_ReturnsNewRunIdAndBlocksDuplicateResubmit()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => MakeActiveFlow(id, ValidClientDataWithSecrets);

        var adapter = new StubCloudFlowManagementClient
        {
            OnResubmit = _ => new CloudFlowResubmitResponse(Accepted: true, NewRunId: "run-new-999")
        };

        using var conn = CreateConnection(fake, dryRun: false, bypassElicitation: true);
        var payload = McpPayload.From(new JsonObject { ["run_id"] = "run-old-1" });

        var first = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "resubmit", flowId.ToString("D"), payload, managementClient: adapter);
        var second = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "resubmit", flowId.ToString("D"), payload, managementClient: adapter);

        Assert.IsFalse(first.IsError == true, first.StructuredContent?.GetRawText());
        Assert.AreEqual("resubmitted", first.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual("run-new-999", first.StructuredContent!.Value.GetProperty("runId").GetString());
        Assert.AreEqual("run-old-1", first.StructuredContent!.Value.GetProperty("originalRunId").GetString());

        Assert.IsTrue(second.IsError == true);
        Assert.AreEqual("duplicate_resubmit_blocked", second.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual(1, adapter.ResubmitCalls);
    }

    [TestMethod]
    public async Task Resubmit_WhenAdapterOmitsOrEchoesOldRunId_ReturnsAcceptedAndNeverInfersNewRunId()
    {
        using var fake = new FakeSdkClient();
        var flowId1 = Guid.NewGuid();
        var flowId2 = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => MakeActiveFlow(id, ValidClientDataWithSecrets);

        var adapterNull = new StubCloudFlowManagementClient
        {
            OnResubmit = _ => new CloudFlowResubmitResponse(Accepted: true, NewRunId: null)
        };
        var adapterEcho = new StubCloudFlowManagementClient
        {
            OnResubmit = req => new CloudFlowResubmitResponse(Accepted: true, NewRunId: req.RunId)
        };

        using var conn = CreateConnection(fake, dryRun: false, bypassElicitation: true);

        var r1 = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "resubmit", flowId1.ToString("D"), McpPayload.From(new JsonObject { ["run_id"] = "old-run-A" }), managementClient: adapterNull);
        var r2 = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "resubmit", flowId2.ToString("D"), McpPayload.From(new JsonObject { ["run_id"] = "old-run-B" }), managementClient: adapterEcho);

        foreach (var r in new[] { r1, r2 })
        {
            Assert.IsFalse(r.IsError == true, r.StructuredContent?.GetRawText());
            var json = r.StructuredContent!.Value;
            Assert.AreEqual("accepted", json.GetProperty("status").GetString());
            Assert.AreEqual(JsonValueKind.Null, json.GetProperty("runId").ValueKind);
        }
    }

    [TestMethod]
    public async Task Resubmit_WhenDeclinedOrDryRun_PerformsZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => MakeActiveFlow(id, ValidClientDataWithSecrets);

        var adapter = new StubCloudFlowManagementClient();
        var payload = McpPayload.From(new JsonObject { ["run_id"] = "run-decline-1" });

        // Declined confirmation -> 0 writes
        using var conn = CreateConnection(fake, dryRun: false, bypassElicitation: false);
        var declined = await CloudFlowRunControlOperations.RunControlAsync(
            conn,
            "resubmit",
            flowId.ToString("D"),
            payload,
            askUser: (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }),
            managementClient: adapter);

        Assert.AreEqual("confirmation_declined", declined.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, adapter.ResubmitCalls);

        // Dry run -> 0 writes
        using var dryConn = CreateConnection(fake, dryRun: true, bypassElicitation: true);
        var dry = await CloudFlowRunControlOperations.RunControlAsync(
            dryConn, "resubmit", flowId.ToString("D"), payload, managementClient: adapter);

        Assert.IsFalse(dry.IsError == true);
        Assert.AreEqual("not_executed", dry.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, adapter.ResubmitCalls);
    }

    [TestMethod]
    public async Task Resubmit_OnTimeout_DoesNotRetry()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => MakeActiveFlow(id, ValidClientDataWithSecrets);

        var adapter = new StubCloudFlowManagementClient
        {
            OnResubmit = _ => throw new TimeoutException("Gateway timed out")
        };

        using var conn = CreateConnection(fake, dryRun: false, bypassElicitation: true);
        var result = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "resubmit", flowId.ToString("D"), McpPayload.From(new JsonObject { ["run_id"] = "run-timeout-1" }), managementClient: adapter);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(1, adapter.ResubmitCalls);
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("timeout_not_retried", details.GetProperty("status").GetString());
        Assert.IsFalse(details.GetProperty("retried").GetBoolean());
    }

    [TestMethod]
    public async Task Cancel_RunningRun_SucceedsSingleRunOnly()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => MakeActiveFlow(id, ValidClientDataWithSecrets);
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity("flowrun", Guid.NewGuid())
            {
                ["name"] = "run-active-42",
                ["status"] = "Running"
            }
        ]);

        var adapter = new StubCloudFlowManagementClient
        {
            OnCancel = req =>
            {
                Assert.AreEqual(flowId, req.FlowId);
                Assert.AreEqual("run-active-42", req.RunId);
                return new CloudFlowCancelResponse(Cancelled: true, Status: "cancelled");
            }
        };

        using var conn = CreateConnection(fake, dryRun: false, bypassElicitation: false);
        var acceptHandler = AcceptConfirmation("confirmCancelFlowRun");
        var result = await CloudFlowRunControlOperations.RunControlAsync(
            conn,
            "cancel",
            flowId.ToString("D"),
            McpPayload.From(new JsonObject { ["run_id"] = "run-active-42" }),
            askUser: acceptHandler,
            managementClient: adapter);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.AreEqual(1, adapter.CancelCalls);
        var json = result.StructuredContent!.Value;
        Assert.AreEqual("cancelled", json.GetProperty("status").GetString());
        Assert.AreEqual("Running", json.GetProperty("previousStatus").GetString());
    }

    [TestMethod]
    [DataRow("Succeeded")]
    [DataRow("Failed")]
    [DataRow("Cancelled")]
    [DataRow("Skipped")]
    [DataRow("TimedOut")]
    public async Task Cancel_TerminalRun_BlocksWithZeroWrites(string terminalStatus)
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => MakeActiveFlow(id, ValidClientDataWithSecrets);
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity("flowrun", Guid.NewGuid())
            {
                ["name"] = "run-done-1",
                ["status"] = terminalStatus
            }
        ]);

        var adapter = new StubCloudFlowManagementClient();
        using var conn = CreateConnection(fake, dryRun: false, bypassElicitation: true);

        var result = await CloudFlowRunControlOperations.RunControlAsync(
            conn,
            "cancel",
            flowId.ToString("D"),
            McpPayload.From(new JsonObject { ["run_id"] = "run-done-1" }),
            managementClient: adapter);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, adapter.CancelCalls);
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("blocked_terminal_run", details.GetProperty("status").GetString());
        Assert.AreEqual(terminalStatus, details.GetProperty("currentRunStatus").GetString());
        Assert.AreEqual(0, details.GetProperty("writesExecuted").GetInt32());
    }

    [TestMethod]
    public async Task TriggerRun_ExplicitHttpRequestTrigger_SucceedsAndRedactsTriggerUrlAndTokens()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => MakeActiveFlow(id, ValidClientDataWithSecrets);

        var adapter = new StubCloudFlowManagementClient
        {
            OnTrigger = _ => new CloudFlowTriggerResponse(
                Accepted: true,
                RunId: "run-triggered-77",
                Message: $"Dispatched with Bearer {SecretBearer}",
                TriggerUrl: $"https://prod-01.westus.logic.azure.com/workflows/x/triggers/manual/paths/invoke?sig={SecretSas}")
        };

        using var conn = CreateConnection(fake, dryRun: false, bypassElicitation: true);
        var result = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "run", flowId.ToString("D"), McpPayload.From(new JsonObject { ["inputs_json"] = "{\"orderId\":123}" }), managementClient: adapter);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.AreEqual(1, adapter.TriggerCalls);
        var json = result.StructuredContent!.Value;
        Assert.AreEqual("triggered", json.GetProperty("status").GetString());
        Assert.AreEqual("run-triggered-77", json.GetProperty("runId").GetString());
        Assert.AreEqual("manual", json.GetProperty("triggerName").GetString());
        Assert.IsTrue(json.GetProperty("secretsRedacted").GetBoolean());
        AssertNoSecretsLeaked(result);
    }

    [TestMethod]
    public async Task TriggerRun_UnsupportedNonRequestTrigger_BlocksWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => MakeActiveFlow(id, RecurrenceClientData);

        var adapter = new StubCloudFlowManagementClient();
        using var conn = CreateConnection(fake, dryRun: false, bypassElicitation: true);

        var result = await CloudFlowRunControlOperations.RunControlAsync(
            conn, "run", flowId.ToString("D"), McpPayload.From(null), managementClient: adapter);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, adapter.TriggerCalls);
        Assert.AreEqual("unsupported_trigger_contract", result.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L381.3 — action_io (read-only, secureInputs / secureOutputs / unknown / error classification)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task ActionIo_SecureOutputsTrue_ReturnsActionStatusWithoutContentOrTokenizedUrl()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity("workflow", flowId) { ["name"] = "F1" }
        ]);

        var adapter = new StubCloudFlowManagementClient
        {
            OnGetActionIo = req =>
            {
                Assert.AreEqual(flowId, req.FlowId);
                Assert.AreEqual("R1", req.RunId);
                Assert.AreEqual("Send", req.ActionName);
                return new CloudFlowActionIoResponse(
                    Outcome: "ok",
                    ActionStatus: "Succeeded",
                    Code: "OK",
                    SecureInputs: false,
                    SecureOutputs: true,
                    Inputs: new JsonObject { ["to"] = "user@contoso.com" },
                    Outputs: new JsonObject { ["body"] = "TOP_SECRET_OUTPUT_CONTENT" },
                    InputsLink: $"https://prod-01.westus.logic.azure.com/inputs?sig={SecretSas}",
                    OutputsLink: $"https://prod-01.westus.logic.azure.com/outputs?sig={SecretSas}");
            }
        };

        var tool = new GetFlowsTool(fake.Client) { FlowManagementClient = adapter };
        var result = tool.get_flows(
            flow_id: flowId.ToString("D"),
            action: "action_io",
            run_id: "R1",
            action_name: "Send");

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.AreEqual(0, writes);
        var json = result.StructuredContent!.Value;
        Assert.AreEqual("Succeeded", json.GetProperty("actionStatus").GetString());
        Assert.IsFalse(json.GetProperty("inputsRedacted").GetBoolean());
        Assert.IsTrue(json.GetProperty("outputsRedacted").GetBoolean());
        Assert.AreEqual("secure_outputs_enabled", json.GetProperty("outputsRedactionReason").GetString());
        Assert.AreEqual(JsonValueKind.Null, json.GetProperty("outputs").ValueKind);
        Assert.IsTrue(json.GetProperty("tokenizedUrlsExcluded").GetBoolean());
        Assert.AreEqual(0, json.GetProperty("writesExecuted").GetInt32());

        var raw = result.StructuredContent!.Value.GetRawText();
        Assert.DoesNotContain("TOP_SECRET_OUTPUT_CONTENT", raw);
        AssertNoSecretsLeaked(result);
    }

    [TestMethod]
    public async Task ActionIo_SecureInputsTrue_ReturnsActionStatusWithoutInputContentOrUrl()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity("workflow", flowId) { ["name"] = "F1" }
        ]);

        var adapter = new StubCloudFlowManagementClient
        {
            OnGetActionIo = _ => new CloudFlowActionIoResponse(
                Outcome: "ok",
                ActionStatus: "Succeeded",
                SecureInputs: true,
                SecureOutputs: false,
                Inputs: new JsonObject { ["secretPayload"] = "TOP_SECRET_INPUT_CONTENT" },
                Outputs: new JsonObject { ["statusCode"] = 200 },
                InputsLink: $"https://prod-01.westus.logic.azure.com/inputs?sig={SecretSas}")
        };

        var result = await CloudFlowRunControlOperations.GetActionIoAsync(
            fake.Client, flowId.ToString("D"), "R1", "Send", adapter);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var json = result.StructuredContent!.Value;
        Assert.AreEqual("Succeeded", json.GetProperty("actionStatus").GetString());
        Assert.IsTrue(json.GetProperty("inputsRedacted").GetBoolean());
        Assert.AreEqual("secure_inputs_enabled", json.GetProperty("inputsRedactionReason").GetString());
        Assert.AreEqual(JsonValueKind.Null, json.GetProperty("inputs").ValueKind);
        Assert.IsFalse(json.GetProperty("outputsRedacted").GetBoolean());
        Assert.DoesNotContain("TOP_SECRET_INPUT_CONTENT", json.GetRawText());
        AssertNoSecretsLeaked(result);
    }

    [TestMethod]
    public async Task ActionIo_UnknownSecurityStatus_BlocksBothInputsAndOutputsFailClosed()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity("workflow", flowId) { ["name"] = "F1" }
        ]);

        var adapter = new StubCloudFlowManagementClient
        {
            OnGetActionIo = _ => new CloudFlowActionIoResponse(
                Outcome: "ok",
                ActionStatus: "Succeeded",
                SecureInputs: null,
                SecureOutputs: null,
                Inputs: new JsonObject { ["data"] = "UNKNOWN_SEC_INPUT" },
                Outputs: new JsonObject { ["data"] = "UNKNOWN_SEC_OUTPUT" })
        };

        var result = await CloudFlowRunControlOperations.GetActionIoAsync(
            fake.Client, flowId.ToString("D"), "R1", "Send", adapter);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var json = result.StructuredContent!.Value;
        Assert.IsTrue(json.GetProperty("inputsRedacted").GetBoolean());
        Assert.IsTrue(json.GetProperty("outputsRedacted").GetBoolean());
        Assert.AreEqual("security_status_unknown", json.GetProperty("inputsRedactionReason").GetString());
        Assert.AreEqual("security_status_unknown", json.GetProperty("outputsRedactionReason").GetString());
        Assert.AreEqual(JsonValueKind.Null, json.GetProperty("inputs").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, json.GetProperty("outputs").ValueKind);
        Assert.DoesNotContain("UNKNOWN_SEC_INPUT", json.GetRawText());
        Assert.DoesNotContain("UNKNOWN_SEC_OUTPUT", json.GetRawText());
    }

    [TestMethod]
    public async Task ActionIo_DistinguishesAccessDeniedVsExpiredVsExternalChannelRequired_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var flowId = Guid.NewGuid();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity("workflow", flowId) { ["name"] = "F1" }
        ]);

        var deniedAdapter = new StubCloudFlowManagementClient
        {
            OnGetActionIo = _ => new CloudFlowActionIoResponse(Outcome: "access_denied")
        };
        var expiredAdapter = new StubCloudFlowManagementClient
        {
            OnGetActionIo = _ => new CloudFlowActionIoResponse(Outcome: "expired_or_not_stored", ActionStatus: "Succeeded")
        };

        var denied = await CloudFlowRunControlOperations.GetActionIoAsync(
            fake.Client, flowId.ToString("D"), "R1", "Send", deniedAdapter);
        var expired = await CloudFlowRunControlOperations.GetActionIoAsync(
            fake.Client, flowId.ToString("D"), "R1", "Send", expiredAdapter);
        var noAdapter = new GetFlowsTool(fake.Client).get_flows(
            flow_id: flowId.ToString("D"), action: "action_io", run_id: "R1", action_name: "Send");

        Assert.IsTrue(denied.IsError == true);
        Assert.AreEqual("access_denied", denied.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual("access_denied", denied.StructuredContent!.Value.GetProperty("details").GetProperty("reason").GetString());

        Assert.IsTrue(expired.IsError == true);
        Assert.AreEqual("expired_or_not_stored", expired.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual("expired_or_not_stored", expired.StructuredContent!.Value.GetProperty("details").GetProperty("reason").GetString());

        Assert.IsTrue(noAdapter.IsError == true);
        Assert.AreEqual("external_channel_required", noAdapter.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());

        Assert.AreEqual(0, writes);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static ConnectionBundle CreateConnection(FakeSdkClient fake, bool dryRun, bool bypassElicitation = false) =>
        new("sandbox", fake.Client, dryRun, null, fake.Client, fake.Client,
            null!, null!, null!, bypassElicitation: bypassElicitation);

    private static Entity MakeActiveFlow(Guid id, string clientData) =>
        new("workflow", id)
        {
            ["name"] = "Active Flow",
            ["category"] = new OptionSetValue(5),
            ["type"] = new OptionSetValue(1),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(1),
            ["statuscode"] = new OptionSetValue(2),
            ["clientdata"] = clientData,
            ["clientdataiscompressed"] = false
        };

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptConfirmation(string field) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [field] = JsonSerializer.Deserialize<JsonElement>("true")
            }
        });

    private static void AssertNoSecretsLeaked(CallToolResult result)
    {
        var combined = (result.StructuredContent?.GetRawText() ?? "") + "\n" +
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

        Assert.DoesNotContain(SecretBearer, combined, "Bearer token must never be leaked");
        Assert.DoesNotContain(SecretSas, combined, "SAS signature must never be leaked");
        Assert.DoesNotContain(SecretAuthDefault, combined, "$authentication defaultValue must never be leaked");
        Assert.DoesNotContain("logic.azure.com", combined, "Signed trigger/action URL must never be leaked");
    }

    private sealed class StubCloudFlowManagementClient : ICloudFlowManagementClient
    {
        public int ResubmitCalls { get; private set; }
        public int CancelCalls { get; private set; }
        public int TriggerCalls { get; private set; }
        public int ActionIoCalls { get; private set; }

        public Func<CloudFlowResubmitRequest, CloudFlowResubmitResponse>? OnResubmit { get; init; }
        public Func<CloudFlowCancelRequest, CloudFlowCancelResponse>? OnCancel { get; init; }
        public Func<CloudFlowTriggerRequest, CloudFlowTriggerResponse>? OnTrigger { get; init; }
        public Func<CloudFlowActionIoRequest, CloudFlowActionIoResponse>? OnGetActionIo { get; init; }

        public Task<CloudFlowResubmitResponse> ResubmitRunAsync(CloudFlowResubmitRequest request, CancellationToken cancellationToken)
        {
            ResubmitCalls++;
            return Task.FromResult(OnResubmit != null
                ? OnResubmit(request)
                : new CloudFlowResubmitResponse(Accepted: true));
        }

        public Task<CloudFlowCancelResponse> CancelRunAsync(CloudFlowCancelRequest request, CancellationToken cancellationToken)
        {
            CancelCalls++;
            return Task.FromResult(OnCancel != null
                ? OnCancel(request)
                : new CloudFlowCancelResponse(Cancelled: true));
        }

        public Task<CloudFlowTriggerResponse> TriggerFlowAsync(CloudFlowTriggerRequest request, CancellationToken cancellationToken)
        {
            TriggerCalls++;
            return Task.FromResult(OnTrigger != null
                ? OnTrigger(request)
                : new CloudFlowTriggerResponse(Accepted: true));
        }

        public Task<CloudFlowActionIoResponse> GetActionIoAsync(CloudFlowActionIoRequest request, CancellationToken cancellationToken)
        {
            ActionIoCalls++;
            return Task.FromResult(OnGetActionIo != null
                ? OnGetActionIo(request)
                : new CloudFlowActionIoResponse(Outcome: "ok", ActionStatus: "Succeeded"));
        }
    }
}
