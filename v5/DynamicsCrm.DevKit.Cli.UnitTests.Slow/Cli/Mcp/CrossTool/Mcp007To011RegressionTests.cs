#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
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
using System.IO;
using System.Linq;
using System.Reflection;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
[DoNotParallelize]
public sealed class Mcp007To011RegressionTests
{
    private string _tempWorkspace = "";

    [TestInitialize]
    public void Initialize()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _tempWorkspace = Path.Combine(Path.GetTempPath(), "devkit-mcp-007-011-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempWorkspace);
    }

    [TestCleanup]
    public void Cleanup()
    {
        InteractiveConfirmation.DefaultTimeout = InteractiveConfirmation.DefaultConfirmationTimeout;
        InteractiveConfirmationContext.ClearCurrent();
        try
        {
            if (!string.IsNullOrWhiteSpace(_tempWorkspace) && Directory.Exists(_tempWorkspace))
                Directory.Delete(_tempWorkspace, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private static void SetProperty(object target, string propertyName, object? value)
    {
        var prop = target.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.IsNotNull(prop, $"Property '{propertyName}' not found on {target.GetType().Name}.");
        prop.SetValue(target, value);
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://union-mcp-test.crm5.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Accept(
        string field, string? textField = null, string? textValue = null, Action<ElicitRequestParams>? onRequest = null) =>
        (req, _) =>
        {
            onRequest?.Invoke(req);
            var content = new Dictionary<string, JsonElement>
            {
                [field] = JsonDocument.Parse("true").RootElement
            };
            if (!string.IsNullOrWhiteSpace(textField))
                content[textField] = JsonSerializer.SerializeToElement(textValue ?? "");
            return Task.FromResult(new ElicitResult { Action = "accept", Content = content });
        };

    private static FaultException<OrganizationServiceFault> MissingAttributeFault(string entity, string attr) =>
        new(new OrganizationServiceFault
        {
            ErrorCode = unchecked((int)0x80041103),
            Message = $"'{entity}' entity doesn't contain attribute with Name = '{attr}' and NameMapping = 'Logical'."
        }, new FaultReason($"Missing attribute {entity}.{attr}"));

    private static EntityMetadata BuildEntity(
        string logicalName,
        AttributeMetadata[] attributes,
        OneToManyRelationshipMetadata[]? manyToOne = null,
        EntityKeyMetadata[]? keys = null)
    {
        var meta = TestMetadata.Entity(logicalName, logicalName, attributes);
        SetProperty(meta, nameof(EntityMetadata.PrimaryIdAttribute), $"{logicalName}id");
        SetProperty(meta, nameof(EntityMetadata.PrimaryNameAttribute), "abizt_name");
        if (manyToOne != null)
            SetProperty(meta, nameof(EntityMetadata.ManyToOneRelationships), manyToOne);
        if (keys != null)
            SetProperty(meta, nameof(EntityMetadata.Keys), keys);
        return meta;
    }

    private static OneToManyRelationshipMetadata MakeRel(string schemaName, string referencingEntity, string referencingAttr, string referencedEntity, bool isManaged = false)
    {
        var rel = new OneToManyRelationshipMetadata
        {
            MetadataId = Guid.NewGuid(),
            SchemaName = schemaName,
            ReferencingEntity = referencingEntity,
            ReferencingAttribute = referencingAttr,
            ReferencedEntity = referencedEntity,
            ReferencedAttribute = $"{referencedEntity}id"
        };
        SetProperty(rel, nameof(RelationshipMetadataBase.IsCustomRelationship), (bool?)true);
        SetProperty(rel, nameof(RelationshipMetadataBase.IsManaged), (bool?)isManaged);
        return rel;
    }

    // =========================================================================
    // MCP-007: Elicitation Diagnostics, Strict Response Matching, S07 Async
    // =========================================================================

    [TestMethod]
    public async Task Mcp007_ElicitationAccepted_AttachesCorrelationAndTimingDiagnosticsToSuccessResult()
    {
        using var fake = new FakeSdkClient();
        var keyId = Guid.NewGuid();
        var keyMeta = new EntityKeyMetadata
        {
            MetadataId = keyId,
            LogicalName = "abizt_mcp_fixture_name_key",
            SchemaName = "abizt_mcp_fixture_name_key",
            DisplayName = new Label("Fixture Name Key", 1033),
            KeyAttributes = ["abizt_name"]
        };
        SetProperty(keyMeta, nameof(EntityKeyMetadata.IsManaged), (bool?)false);
        SetProperty(keyMeta, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);

        var entityMeta = BuildEntity("abizt_mcp_target_a", [TestMetadata.String("abizt_name", "Name")], keys: [keyMeta]);
        var deleted = false;
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            DeleteEntityKeyRequest => MarkDeleted(),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        OrganizationResponse MarkDeleted()
        {
            deleted = true;
            return new DeleteEntityKeyResponse();
        }

        ElicitRequestParams? capturedForm = null;
        using (InteractiveConfirmationContext.Begin())
        {
            var result = await ManageEntityKeyTool.RunAsync(
                MakeBundle(fake),
                "delete",
                "abizt_mcp_target_a",
                "abizt_mcp_fixture_name_key",
                null,
                McpPayload.From(null),
                CancellationToken.None,
                Accept("confirmDeleteAlternateKey", onRequest: f => capturedForm = f),
                () => Task.FromResult(_tempWorkspace));

            Assert.IsFalse(result.IsError == true, Text(result));
            Assert.IsTrue(deleted);
            Assert.IsNotNull(capturedForm);
            Assert.AreEqual("form", capturedForm.Mode);

            var structured = result.StructuredContent!.Value;
            Assert.IsTrue(structured.TryGetProperty("elicitation", out var elicitation), "Success result must include elicitation diagnostics.");
            Assert.AreEqual("accepted", elicitation.GetProperty("decision").GetString());
            Assert.AreEqual("form", elicitation.GetProperty("mode").GetString());
            Assert.AreEqual("form_advertised", elicitation.GetProperty("clientCapability").GetString());
            Assert.AreEqual("accept", elicitation.GetProperty("rawOutcome").GetString());
            Assert.AreEqual("confirmDeleteAlternateKey", elicitation.GetProperty("confirmedField").GetString());
            Assert.IsFalse(elicitation.GetProperty("bypassPolicyActive").GetBoolean());
            Assert.IsFalse(string.IsNullOrWhiteSpace(elicitation.GetProperty("requestId").GetString()));

            var requestedAt = DateTimeOffset.Parse(elicitation.GetProperty("requestedAtUtc").GetString()!);
            var respondedAt = DateTimeOffset.Parse(elicitation.GetProperty("respondedAtUtc").GetString()!);
            var mutationStartedAt = DateTimeOffset.Parse(elicitation.GetProperty("mutationStartedAtUtc").GetString()!);
            Assert.IsTrue(requestedAt <= respondedAt, "requestedAtUtc must precede respondedAtUtc.");
            Assert.IsTrue(respondedAt <= mutationStartedAt, "Dataverse mutation must start only after elicitation response.");
        }
    }

    [TestMethod]
    public async Task Mcp007_ElicitationBlocksUnexpectedFieldsFromAnotherRequest_False_Timeout_And_Unavailable()
    {
        // 1. Response from a different request (unexpected field) -> ResponseMismatch
        var foreignOutcome = await InteractiveConfirmation.RequestAsync(
            askUser: (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmDeleteReport"] = JsonDocument.Parse("true").RootElement,
                    ["confirmDeleteWebResource"] = JsonDocument.Parse("true").RootElement
                }
            }),
            message: "Delete report?",
            field: "confirmDeleteReport",
            title: "Confirm",
            cancellationToken: CancellationToken.None);
        Assert.AreEqual(ConfirmationDecision.ResponseMismatch, foreignOutcome.Decision);
        var foreignBlocked = InteractiveConfirmation.BuildBlockedResult(foreignOutcome, "Deleting report");
        Assert.AreEqual("confirmation_response_mismatch", foreignBlocked.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(foreignBlocked.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.AreEqual("unexpected_response_fields", foreignBlocked.StructuredContent!.Value.GetProperty("elicitation").GetProperty("rawOutcome").GetString());

        // 2. Response with ONLY another request's field -> ResponseMismatch
        var wrongFieldOnly = await InteractiveConfirmation.RequestAsync(
            askUser: (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmDeleteWebResource"] = JsonDocument.Parse("true").RootElement
                }
            }),
            message: "Delete report?",
            field: "confirmDeleteReport",
            title: "Confirm",
            cancellationToken: CancellationToken.None);
        Assert.AreEqual(ConfirmationDecision.ResponseMismatch, wrongFieldOnly.Decision);

        // 3. Explicit false with treatFalseAsDeclined=true -> Declined
        var falseOutcome = await InteractiveConfirmation.RequestAsync(
            askUser: (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmDeleteReport"] = JsonDocument.Parse("false").RootElement
                }
            }),
            message: "Delete report?",
            field: "confirmDeleteReport",
            title: "Confirm",
            cancellationToken: CancellationToken.None,
            treatFalseAsDeclined: true);
        Assert.AreEqual(ConfirmationDecision.Declined, falseOutcome.Decision);

        // 4. Real timeout via DefaultTimeout -> TimedOut
        InteractiveConfirmation.DefaultTimeout = TimeSpan.FromMilliseconds(30);
        var timedOut = await InteractiveConfirmation.RequestAsync(
            askUser: async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new ElicitResult { Action = "accept" };
            },
            message: "Delete report?",
            field: "confirmDeleteReport",
            title: "Confirm",
            cancellationToken: CancellationToken.None);
        Assert.AreEqual(ConfirmationDecision.TimedOut, timedOut.Decision);
        var timeoutBlocked = InteractiveConfirmation.BuildBlockedResult(timedOut, "Deleting report");
        Assert.AreEqual("confirmation_timeout", timeoutBlocked.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(timeoutBlocked.StructuredContent!.Value.GetProperty("executed").GetBoolean());

        // 5. Missing form -> Unsupported
        var unsupported = await InteractiveConfirmation.RequestAsync(
            askUser: null,
            message: "Delete report?",
            field: "confirmDeleteReport",
            title: "Confirm",
            cancellationToken: CancellationToken.None,
            bypassWhenUnsupported: false);
        Assert.AreEqual(ConfirmationDecision.Unsupported, unsupported.Decision);
    }

    [TestMethod]
    public async Task Mcp007_SequentialCalls_HaveDistinctRequestIds_AndNoDiagnosticLeaksToNonElicitedCall()
    {
        string? firstRequestId;
        string? secondRequestId;

        using (InteractiveConfirmationContext.Begin())
        {
            var outcome1 = await InteractiveConfirmation.RequestAsync(
                Accept("confirmDeleteChoice"), "Delete 1?", "confirmDeleteChoice", "Confirm 1", CancellationToken.None);
            Assert.AreEqual(ConfirmationDecision.Accepted, outcome1.Decision);
            var res1 = McpToolResults.Success("Deleted 1", new { status = "deleted" });
            firstRequestId = res1.StructuredContent!.Value.GetProperty("elicitation").GetProperty("requestId").GetString();
        }

        using (InteractiveConfirmationContext.Begin())
        {
            var outcome2 = await InteractiveConfirmation.RequestAsync(
                Accept("confirmDeleteChoice"), "Delete 2?", "confirmDeleteChoice", "Confirm 2", CancellationToken.None);
            Assert.AreEqual(ConfirmationDecision.Accepted, outcome2.Decision);
            var res2 = McpToolResults.Success("Deleted 2", new { status = "deleted" });
            secondRequestId = res2.StructuredContent!.Value.GetProperty("elicitation").GetProperty("requestId").GetString();
        }

        using (InteractiveConfirmationContext.Begin())
        {
            var plain = McpToolResults.Success("Read ok", new { status = "ok" });
            Assert.IsFalse(plain.StructuredContent!.Value.TryGetProperty("elicitation", out _),
                "Non-elicited tool calls must not inherit elicitation diagnostics from earlier calls.");
        }

        Assert.IsFalse(string.IsNullOrWhiteSpace(firstRequestId));
        Assert.IsFalse(string.IsNullOrWhiteSpace(secondRequestId));
        Assert.AreNotEqual(firstRequestId, secondRequestId);
    }

    [TestMethod]
    public async Task Mcp007_S07_ColumnUpdateDeleteOptions_RunsAsyncElicitationAndReportsDiagnostics()
    {
        using var fake = new FakeSdkClient();
        var optionSet = new OptionSetMetadata
        {
            IsGlobal = false,
            Options =
            {
                new OptionMetadata(new Label("Keep", 1033), 101000000),
                new OptionMetadata(new Label("Remove This", 1033), 101000001)
            }
        };
        var picklist = new PicklistAttributeMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "abizt_delete_local_option",
            SchemaName = "abizt_delete_local_option",
            DisplayName = new Label("Delete Local Option", 1033),
            OptionSet = optionSet
        };
        SetProperty(picklist, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProperty(picklist, nameof(AttributeMetadata.IsManaged), (bool?)false);

        var entityMeta = BuildEntity("abizt_mcp_fixture", [picklist]);
        var deletedValues = new List<int>();
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            RetrieveAttributeRequest => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = picklist } },
            DeleteOptionValueRequest delOpt => HandleDeleteOption(delOpt),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);

        OrganizationResponse HandleDeleteOption(DeleteOptionValueRequest req)
        {
            deletedValues.Add(req.Value);
            return new DeleteOptionValueResponse();
        }

        var tool = new ManageColumnTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null)
        {
            _envFolder = "default",
            _environmentHost = "union-mcp-test.crm5.dynamics.com",
            _workspaceFolder = _tempWorkspace
        };

        // 1. Declined (checkbox=false) -> confirmation_declined, option NOT deleted
        tool.AskUser = (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement> { ["confirmDeleteColumnOptions"] = JsonDocument.Parse("false").RootElement }
        });
        var declined = await tool.manage_column_async(
            entity_name: "abizt_mcp_fixture",
            logical_name: "abizt_delete_local_option",
            delete_options: "[101000001]");
        Assert.AreEqual("confirmation_declined", declined.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, deletedValues.Count);

        // 2. Async accept -> deletes option, saves backup, includes elicitation diagnostics
        tool.AskUser = async (req, ct) =>
        {
            await Task.Yield();
            Assert.AreEqual("form", req.Mode);
            return new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement> { ["confirmDeleteColumnOptions"] = JsonDocument.Parse("true").RootElement }
            };
        };
        using (InteractiveConfirmationContext.Begin())
        {
            var accepted = await tool.manage_column_async(
                entity_name: "abizt_mcp_fixture",
                logical_name: "abizt_delete_local_option",
                delete_options: "[101000001]");
            Assert.IsFalse(accepted.IsError == true, Text(accepted));
            CollectionAssert.AreEqual(new[] { 101000001 }, deletedValues);
            var elicitation = accepted.StructuredContent!.Value.GetProperty("elicitation");
            Assert.AreEqual("accepted", elicitation.GetProperty("decision").GetString());
            Assert.AreEqual("confirmDeleteColumnOptions", elicitation.GetProperty("confirmedField").GetString());
            Assert.IsTrue(elicitation.TryGetProperty("mutationStartedAtUtc", out _));
        }
    }

    // =========================================================================
    // MCP-008: appaction (no onclickeventformula) & appactionrule (definition)
    // =========================================================================

    [TestMethod]
    public async Task Mcp008_CommandDeleteAndRemoveFlyoutItem_AvoidInvalidColumnsAndPreserveFormulaMetadata()
    {
        using var fake = new FakeSdkClient();
        var cmdId = Guid.NewGuid();
        var flyoutId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var removeItemId = Guid.NewGuid();
        var keepItemId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();
        var compLibId = Guid.NewGuid();
        var jsWrId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var entityId = Guid.NewGuid();

        var commands = new Dictionary<Guid, Entity>
        {
            [cmdId] = new Entity("appaction", cmdId)
            {
                ["appactionid"] = cmdId,
                ["name"] = "abizt_mcp_delete_command",
                ["uniquename"] = "abizt_mcp_delete_command",
                ["buttonlabeltext"] = "MCP Delete Command",
                ["location"] = new OptionSetValue(0),
                ["type"] = new OptionSetValue(0),
                ["sequence"] = 40000m,
                ["ismanaged"] = false,
                ["contextvalue"] = "abizt_mcp_fixture",
                ["contextentity"] = new EntityReference("entity", entityId),
                ["appmoduleid"] = new EntityReference("appmodule", appId),
                ["onclickeventtype"] = new OptionSetValue(1),
                ["onclickeventformulacomponentlibrary"] = "abizt_cmd_lib",
                ["onclickeventformulacomponentlibraryid"] = new EntityReference("canvasapp", compLibId) { Name = "Cmd Library" },
                ["onclickeventformulacomponentname"] = "abizt_fixture_defaultcommandlibrary",
                ["onclickeventformulafunctionname"] = "OnSelect",
                ["onclickeventjavascriptwebresourceid"] = new EntityReference("webresource", jsWrId) { Name = "abizt_/cmd.js" },
                ["onclickeventjavascriptfunctionname"] = "runAction",
                ["onclickeventjavascriptparameters"] = "[{\"type\":5}]"
            },
            [flyoutId] = new Entity("appaction", flyoutId)
            {
                ["appactionid"] = flyoutId,
                ["name"] = "Flyout",
                ["buttonlabeltext"] = "MCP Delete Fixture Flyout",
                ["type"] = new OptionSetValue(1),
                ["ismanaged"] = false
            },
            [groupId] = new Entity("appaction", groupId)
            {
                ["appactionid"] = groupId,
                ["name"] = "Group",
                ["type"] = new OptionSetValue(3),
                ["parentappactionid"] = new EntityReference("appaction", flyoutId),
                ["ismanaged"] = false
            },
            [removeItemId] = new Entity("appaction", removeItemId)
            {
                ["appactionid"] = removeItemId,
                ["name"] = "RemoveItem",
                ["uniquename"] = "abizt_remove_item",
                ["buttonlabeltext"] = "Remove Item",
                ["location"] = new OptionSetValue(0),
                ["type"] = new OptionSetValue(0),
                ["sequence"] = 200m,
                ["ismanaged"] = false,
                ["contextvalue"] = "abizt_mcp_fixture",
                ["contextentity"] = new EntityReference("entity", entityId),
                ["parentappactionid"] = new EntityReference("appaction", groupId),
                ["appmoduleid"] = new EntityReference("appmodule", appId),
                ["onclickeventtype"] = new OptionSetValue(0)
            },
            [keepItemId] = new Entity("appaction", keepItemId)
            {
                ["appactionid"] = keepItemId,
                ["name"] = "KeepItem",
                ["buttonlabeltext"] = "Keep Item",
                ["type"] = new OptionSetValue(0),
                ["parentappactionid"] = new EntityReference("appaction", groupId),
                ["ismanaged"] = false
            }
        };

        var ruleEntity = new Entity("appactionrule", ruleId)
        {
            ["appactionruleid"] = ruleId,
            ["name"] = "ExclusiveRule",
            ["uniquename"] = "abizt_exclusive_rule",
            ["type"] = new OptionSetValue(0),
            ["definition"] = "{\"type\":\"ValueRule\"}",
            ["contextvalue"] = "abizt_mcp_fixture",
            ["ismanaged"] = false
        };

        var deletedTargets = new List<(string Entity, Guid Id)>();
        var createdEntities = new List<Entity>();

        fake.OnRetrieveMultiple = query =>
        {
            if (query is FetchExpression fe)
            {
                Assert.IsFalse(fe.Query.Contains("onclickeventformula'", StringComparison.OrdinalIgnoreCase),
                    $"FetchXML must not query nonexistent appaction.onclickeventformula: {fe.Query}");
                foreach (var kv in commands)
                {
                    if (fe.Query.Contains(kv.Key.ToString(), StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([kv.Value]);
                }
                return new EntityCollection();
            }
            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "appaction")
                {
                    if (qe.ColumnSet.Columns.Contains("onclickeventformula", StringComparer.OrdinalIgnoreCase))
                        throw MissingAttributeFault("appaction", "onclickeventformula");
                    if (qe.LinkEntities.Count > 0)
                        return new EntityCollection([new Entity("appaction", cmdId)]);
                    return new EntityCollection();
                }
                if (qe.EntityName == "appactionrule")
                {
                    if (qe.ColumnSet.Columns.Contains("rule", StringComparer.OrdinalIgnoreCase))
                        throw MissingAttributeFault("appactionrule", "rule");
                    var linkedAppId = qe.LinkEntities.FirstOrDefault()?.LinkCriteria.Conditions
                        .FirstOrDefault(c => c.AttributeName == "appactionid")?.Values.FirstOrDefault();
                    if (linkedAppId is Guid g && g == cmdId)
                        return new EntityCollection([ruleEntity]);
                    return new EntityCollection();
                }
            }
            return new EntityCollection();
        };

        fake.OnDelete = (entity, id) =>
        {
            deletedTargets.Add((entity, id));
            if (entity == "appaction") commands.Remove(id);
        };

        fake.OnCreate = e =>
        {
            Assert.IsFalse(e.Contains("onclickeventformula"), "Undo must never write nonexistent onclickeventformula.");
            Assert.IsFalse(e.LogicalName == "appactionrule" && e.Contains("rule"), "Undo must never write nonexistent appactionrule.rule.");
            createdEntities.Add(e);
            return e.Id == Guid.Empty ? Guid.NewGuid() : e.Id;
        };

        fake.OnExecute = req => req switch
        {
            ExecuteTransactionRequest tx => HandleTx(tx),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        OrganizationResponse HandleTx(ExecuteTransactionRequest tx)
        {
            foreach (var r in tx.Requests.OfType<DeleteRequest>())
            {
                deletedTargets.Add((r.Target.LogicalName, r.Target.Id));
                if (r.Target.LogicalName == "appaction") commands.Remove(r.Target.Id);
            }
            return new ExecuteTransactionResponse { Results = { ["Responses"] = new OrganizationResponseCollection() } };
        }

        var tool = new ManageCommandTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false))
        {
            WorkspaceFolder = _tempWorkspace,
            EnvironmentLabel = "default",
            EnvironmentHost = "union-mcp-test.crm5.dynamics.com"
        };

        // U09: command/delete
        tool.AskUser = Accept("confirmDeleteCommand");
        var u09 = await tool.manage_command_async(action: "delete", command_id: cmdId.ToString("D"));
        Assert.IsFalse(u09.IsError == true, Text(u09));
        var u09BackupPath = u09.StructuredContent!.Value.GetProperty("backupPath").GetString();
        Assert.IsTrue(!string.IsNullOrWhiteSpace(u09BackupPath) && File.Exists(u09BackupPath));
        using (var backupDoc = JsonDocument.Parse(File.ReadAllText(u09BackupPath!)))
        {
            var cmdJson = backupDoc.RootElement.GetProperty("data").GetProperty("commands")[0];
            Assert.AreEqual("abizt_cmd_lib", cmdJson.GetProperty("onclickFormulaComponentLibrary").GetString());
            Assert.AreEqual("abizt_fixture_defaultcommandlibrary", cmdJson.GetProperty("onclickFormulaComponentName").GetString());
            Assert.AreEqual("OnSelect", cmdJson.GetProperty("onclickFormulaFunctionName").GetString());
            Assert.AreEqual("runAction", cmdJson.GetProperty("onclickJavaScriptFunction").GetString());
            Assert.AreEqual(jsWrId.ToString("D"), cmdJson.GetProperty("onclickJavaScriptWebResourceId").GetString());
            var ruleJson = backupDoc.RootElement.GetProperty("data").GetProperty("exclusiveRules")[0];
            Assert.AreEqual("{\"type\":\"ValueRule\"}", ruleJson.GetProperty("definition").GetString());
        }
        Assert.IsTrue(commands.ContainsKey(flyoutId) && commands.ContainsKey(keepItemId));

        // U09 Undo verifies restored attributes are valid
        var undoRes = await tool.manage_command_async(action: "undo", backup_path: u09BackupPath);
        Assert.IsFalse(undoRes.IsError == true, Text(undoRes));
        var restoredCmd = createdEntities.First(e => e.LogicalName == "appaction");
        Assert.AreEqual("abizt_fixture_defaultcommandlibrary", restoredCmd.GetAttributeValue<string>("onclickeventformulacomponentname"));
        Assert.AreEqual("OnSelect", restoredCmd.GetAttributeValue<string>("onclickeventformulafunctionname"));
        var restoredRule = createdEntities.First(e => e.LogicalName == "appactionrule");
        Assert.AreEqual("{\"type\":\"ValueRule\"}", restoredRule.GetAttributeValue<string>("definition"));

        // U10: command/remove_flyout_item
        tool.AskUser = Accept("confirmRemoveFlyoutItem");
        var u10 = await tool.manage_command_async(action: "remove_flyout_item", command_id: removeItemId.ToString("D"));
        Assert.IsFalse(u10.IsError == true, Text(u10));
        var u10BackupPath = u10.StructuredContent!.Value.GetProperty("backupPath").GetString();
        Assert.IsTrue(!string.IsNullOrWhiteSpace(u10BackupPath) && File.Exists(u10BackupPath));
        Assert.IsFalse(commands.ContainsKey(removeItemId), "Remove Item must be deleted.");
        Assert.IsTrue(commands.ContainsKey(flyoutId), "Flyout container must remain.");
        Assert.IsTrue(commands.ContainsKey(keepItemId), "Keep Item must remain.");
    }

    // =========================================================================
    // MCP-009: workflow delete must NOT query nonexistent canbedeleted
    // =========================================================================

    [TestMethod]
    [DataRow("flow", 5, true, "confirmDeleteAutomation", null, null)]
    [DataRow("workflow", 0, true, "confirmDeleteAutomation", null, null)]
    [DataRow("business_rule", 2, true, "confirmDeleteAutomation", null, null)]
    [DataRow("bpf", 4, false, "confirmDeleteBpf", "confirmProcessName", "abizt_mcp_bpf")]
    public async Task Mcp009_AutomationDelete_DoesNotQueryCanBeDeleted_AndSavesExpectedBackupType(
        string resource, int category, bool expectedUndoSupported, string confirmField, string? textField, string? textValue)
    {
        using var fake = new FakeSdkClient();
        var id = Guid.NewGuid();
        var deleted = false;

        fake.OnRetrieve = (entity, recId, cols) =>
        {
            Assert.AreEqual("workflow", entity);
            if (cols.Columns.Contains("canbedeleted", StringComparer.OrdinalIgnoreCase))
                throw MissingAttributeFault("workflow", "canbedeleted");
            return new Entity("workflow", recId)
            {
                ["name"] = $"MCP Test {resource}",
                ["uniquename"] = "abizt_mcp_bpf",
                ["category"] = new OptionSetValue(category),
                ["type"] = new OptionSetValue(1),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1),
                ["ismanaged"] = false,
                ["primaryentity"] = "abizt_mcp_fixture",
                ["clientdata"] = "{\"properties\":{}}",
                ["xaml"] = "<Activity />"
            };
        };
        fake.OnExecute = req => req switch
        {
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnDelete = (ent, delId) => { if (ent == "workflow" && delId == id) deleted = true; };

        var result = await AutomationDelete.RunAsync(
            MakeBundle(fake),
            resource,
            id,
            Accept(confirmField, textField, textValue),
            () => Task.FromResult<string?>(_tempWorkspace),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsTrue(deleted);
        var backupPath = result.StructuredContent!.Value.GetProperty("backupPath").GetString();
        Assert.IsTrue(!string.IsNullOrWhiteSpace(backupPath) && File.Exists(backupPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(backupPath!));
        Assert.AreEqual(2, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.AreEqual(expectedUndoSupported, doc.RootElement.GetProperty("undoSupported").GetBoolean());
    }

    // =========================================================================
    // MCP-010 & MCP-011: relationship/remove_target 2FA + readback + recheck
    // =========================================================================

    [TestMethod]
    public async Task Mcp010_And_Mcp011_RemoveTarget_EnforcesTypedTargetName_RechecksBeforeMutation_AndReportsRetainedReferences()
    {
        using var fake = new FakeSdkClient();
        var sourceEntity = "abizt_mcp_target_a";
        var lookupCol = "abizt_retest_poly_20261209";
        var targetToRemove = "abizt_mcp_retest_target_20261209";
        var targetKeep1 = "abizt_mcp_fixture";
        var targetKeep2 = "abizt_mcp_target_b";

        var relRemove = MakeRel("abizt_mcp_retest_poly_20261209_target", sourceEntity, lookupCol, targetToRemove);
        var relKeep1 = MakeRel("abizt_mcp_retest_poly_20261209_fixture", sourceEntity, lookupCol, targetKeep1);
        var relKeep2 = MakeRel("abizt_mcp_retest_poly_20261209_target_b", sourceEntity, lookupCol, targetKeep2);

        var activeRels = new List<OneToManyRelationshipMetadata> { relRemove, relKeep1, relKeep2 };
        var lookupAttr = new LookupAttributeMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = lookupCol,
            SchemaName = lookupCol,
            DisplayName = new Label("Retest Poly", 1033),
            Targets = [targetKeep1, targetKeep2, targetToRemove]
        };

        EntityMetadata CurrentSourceMeta()
        {
            lookupAttr.Targets = activeRels.Select(r => r.ReferencedEntity).ToArray();
            return BuildEntity(sourceEntity, [lookupAttr], manyToOne: activeRels.ToArray());
        }

        var targetMeta = BuildEntity(targetToRemove, [TestMetadata.String("abizt_name", "Name")]);
        var keep1Meta = BuildEntity(targetKeep1, [TestMetadata.String("abizt_name", "Name")]);
        var deleteCount = 0;

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { CurrentSourceMeta(), targetMeta, keep1Meta } } },
            RetrieveEntityRequest re when re.LogicalName == sourceEntity => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = CurrentSourceMeta() } },
            RetrieveEntityRequest re when re.LogicalName == targetToRemove => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = targetMeta } },
            RetrieveEntityRequest re when re.LogicalName == targetKeep1 => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = keep1Meta } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            DeleteRelationshipRequest delReq => HandleDeleteRel(delReq),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        OrganizationResponse HandleDeleteRel(DeleteRelationshipRequest delReq)
        {
            deleteCount++;
            activeRels.RemoveAll(r => string.Equals(r.SchemaName, delReq.Name, StringComparison.OrdinalIgnoreCase));
            return new DeleteRelationshipResponse();
        }

        // Simulate Dataverse keeping the existing orphaned EntityReference on a source record after DeleteRelationshipRequest.
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity(sourceEntity, Guid.NewGuid())
            {
                [lookupCol] = new EntityReference(targetToRemove, Guid.NewGuid()) { Name = "MCP-DEL S09 target" }
            }
        ]);

        var tool = new ManageRelationshipTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false))
        {
            WorkspaceFolder = _tempWorkspace,
            EnvironmentLabel = "default"
        };

        // 1. Blank or wrong typed target name -> Blocked (confirmation_text_mismatch), 0 deletes
        ElicitRequestParams? capturedForm = null;
        tool.AskUser = Accept("confirmRemoveLookupTarget", "confirmTargetEntityName", "", f => capturedForm = f);
        var blankRes = await tool.manage_relationship_async("remove_target", entity_name: sourceEntity, attribute_name: lookupCol, referenced_entity: targetToRemove);
        Assert.AreEqual("confirmation_text_mismatch", blankRes.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, deleteCount);
        Assert.IsNotNull(capturedForm);
        StringAssert.Contains(capturedForm.Message, sourceEntity);
        StringAssert.Contains(capturedForm.Message, lookupCol);
        StringAssert.Contains(capturedForm.Message, targetToRemove);
        Assert.IsTrue(capturedForm.RequestedSchema!.Properties.ContainsKey("confirmTargetEntityName"));

        tool.AskUser = Accept("confirmRemoveLookupTarget", "confirmTargetEntityName", "wrong_target");
        var wrongRes = await tool.manage_relationship_async("remove_target", entity_name: sourceEntity, attribute_name: lookupCol, referenced_entity: targetToRemove);
        Assert.AreEqual("confirmation_text_mismatch", wrongRes.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, deleteCount);

        // 2. Pre-mutation target-count recheck: if target count drops to 1 during confirmation, abort before delete
        var shrunkTool = new ManageRelationshipTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false))
        {
            WorkspaceFolder = _tempWorkspace,
            EnvironmentLabel = "default",
            AskUser = (req, ct) =>
            {
                // Concurrent removal leaves only targetToRemove!
                activeRels.RemoveAll(r => r != relRemove);
                return Accept("confirmRemoveLookupTarget", "confirmTargetEntityName", targetToRemove)(req, ct);
            }
        };
        var shrunkRes = await shrunkTool.manage_relationship_async("remove_target", entity_name: sourceEntity, attribute_name: lookupCol, referenced_entity: targetToRemove);
        Assert.IsTrue(shrunkRes.IsError == true, Text(shrunkRes));
        StringAssert.Contains(Text(shrunkRes), "Cannot remove the last target");
        Assert.AreEqual(0, deleteCount);

        // Restore all 3 targets for actual success path
        activeRels.Clear();
        activeRels.AddRange([relRemove, relKeep1, relKeep2]);

        // 3. Exact target logical name typed -> succeeds, reports accurate readback (remainingTargets=2, retainedLookupReferences=1)
        tool.AskUser = Accept("confirmRemoveLookupTarget", "confirmTargetEntityName", targetToRemove);
        CallToolResult okRes;
        using (InteractiveConfirmationContext.Begin())
        {
            okRes = await tool.manage_relationship_async("remove_target", entity_name: sourceEntity, attribute_name: lookupCol, referenced_entity: targetToRemove);
        }
        Assert.IsFalse(okRes.IsError == true, Text(okRes));
        Assert.AreEqual(1, deleteCount);

        var structured = okRes.StructuredContent!.Value;
        Assert.AreEqual("TargetRemoved", structured.GetProperty("status").GetString());
        Assert.IsTrue(structured.GetProperty("published").GetBoolean());
        Assert.IsTrue(structured.GetProperty("targetRemovedFromMetadata").GetBoolean());
        var remaining = structured.GetProperty("remainingTargets").EnumerateArray().Select(x => x.GetString()).ToArray();
        CollectionAssert.AreEqual(new[] { targetKeep1, targetKeep2 }, remaining);
        Assert.AreEqual(1, structured.GetProperty("retainedLookupReferences").GetInt32());
        Assert.IsFalse(structured.GetProperty("retainedLookupReferencesHasMore").GetBoolean());
        Assert.IsFalse(Text(okRes).Contains("data stored in this lookup target has been lost", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(Text(okRes), "orphaned reference");
        Assert.IsTrue(structured.TryGetProperty("elicitation", out _));

        // 4. Attempting remove_target when only 1 target remains is blocked immediately
        activeRels.Remove(relKeep2); // only targetKeep1 left
        var lastTargetErr = await tool.manage_relationship_async("remove_target", entity_name: sourceEntity, attribute_name: lookupCol, referenced_entity: targetKeep1);
        Assert.IsTrue(lastTargetErr.IsError == true, Text(lastTargetErr));
        StringAssert.Contains(Text(lastTargetErr), "Cannot remove the last target");
        Assert.AreEqual(1, deleteCount);
    }

    // =========================================================================
    // MCP-011: column/delete polymorphic multi-target block & single-target 2FA
    // =========================================================================

    [TestMethod]
    public async Task Mcp011_ColumnDelete_PolymorphicLookup_BlocksMultiTarget_AllowsSingleTargetWithTypedName_AndRechecksBeforeMutation()
    {
        using var fake = new FakeSdkClient();
        var sourceEntity = "abizt_mcp_target_a";
        var colName = "abizt_retest_poly_20261209";
        var attrId = Guid.NewGuid();

        var rel1 = MakeRel("abizt_poly_rel_1", sourceEntity, colName, "abizt_mcp_fixture");
        var rel2 = MakeRel("abizt_poly_rel_2", sourceEntity, colName, "abizt_mcp_target_b");
        var rel3 = MakeRel("abizt_poly_rel_3", sourceEntity, colName, "abizt_mcp_target_c");

        var currentRels = new List<OneToManyRelationshipMetadata> { rel1, rel2, rel3 };
        var attrExists = true;

        EntityMetadata BuildCurrentMeta()
        {
            var attrs = new List<AttributeMetadata>();
            if (attrExists)
            {
                var lkp = new LookupAttributeMetadata
                {
                    MetadataId = attrId,
                    LogicalName = colName,
                    SchemaName = colName,
                    DisplayName = new Label("Poly Lookup", 1033),
                    Targets = currentRels.Select(r => r.ReferencedEntity).ToArray()
                };
                SetProperty(lkp, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
                SetProperty(lkp, nameof(AttributeMetadata.IsManaged), (bool?)false);
                attrs.Add(lkp);
            }
            return BuildEntity(sourceEntity, attrs.ToArray(), manyToOne: attrExists ? currentRels.ToArray() : []);
        }

        var deletedCols = new List<string>();
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { BuildCurrentMeta() } } },
            RetrieveEntityRequest r when r.LogicalName == "abizt_mcp_fixture" => TestMetadata.PublishedTable(r),
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = BuildCurrentMeta() } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            DeleteAttributeRequest del => HandleDeleteAttr(del),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        OrganizationResponse HandleDeleteAttr(DeleteAttributeRequest del)
        {
            deletedCols.Add(del.LogicalName);
            attrExists = false;
            return new DeleteAttributeResponse();
        }

        var conn = MakeBundle(fake);

        // 1. With 3 targets -> blocked immediately, reports target count (3), no Elicitation
        var elicitCalled = false;
        var blocked3 = await ColumnDeleteOperation.RunAsync(
            conn, sourceEntity, colName, McpPayload.From(null),
            Accept("confirmDeleteColumn", "confirmColumnName", colName, _ => elicitCalled = true),
            CancellationToken.None, () => Task.FromResult(_tempWorkspace));
        Assert.IsTrue(blocked3.IsError == true, Text(blocked3));
        Assert.IsFalse(elicitCalled);
        Assert.AreEqual("blocked_multiple_targets", blocked3.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual(3, blocked3.StructuredContent!.Value.GetProperty("details").GetProperty("targetCount").GetInt32());
        StringAssert.Contains(Text(blocked3), "still has 3 targets");

        // 2. Reduce to 1 target, but test pre-mutation recheck if a 2nd target is added concurrently during confirmation
        currentRels.Clear();
        currentRels.Add(rel1);
        var recheckBlocked = await ColumnDeleteOperation.RunAsync(
            conn, sourceEntity, colName, McpPayload.From(null),
            (req, ct) =>
            {
                currentRels.Add(rel2); // concurrent add_target during confirmation
                return Accept("confirmDeleteColumn", "confirmColumnName", colName)(req, ct);
            },
            CancellationToken.None, () => Task.FromResult(_tempWorkspace));
        Assert.IsTrue(recheckBlocked.IsError == true, Text(recheckBlocked));
        Assert.AreEqual("blocked_multiple_targets", recheckBlocked.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual(0, deletedCols.Count);

        // 3. Back to 1 target: wrong typed column name -> confirmation_text_mismatch
        currentRels.Clear();
        currentRels.Add(rel1);
        var mismatch = await ColumnDeleteOperation.RunAsync(
            conn, sourceEntity, colName, McpPayload.From(null),
            Accept("confirmDeleteColumn", "confirmColumnName", "wrong_col"),
            CancellationToken.None, () => Task.FromResult(_tempWorkspace));
        Assert.AreEqual("confirmation_text_mismatch", mismatch.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, deletedCols.Count);

        // 4. Exactly 1 target + exact column logical name -> deletes and verifies deletion on readback
        CallToolResult deleted;
        using (InteractiveConfirmationContext.Begin())
        {
            deleted = await ColumnDeleteOperation.RunAsync(
                conn, sourceEntity, colName, McpPayload.From(null),
                Accept("confirmDeleteColumn", "confirmColumnName", colName),
                CancellationToken.None, () => Task.FromResult(_tempWorkspace));
        }
        Assert.IsFalse(deleted.IsError == true, Text(deleted));
        CollectionAssert.AreEqual(new[] { colName }, deletedCols);
        Assert.AreEqual("deleted", deleted.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsTrue(deleted.StructuredContent!.Value.GetProperty("verifiedDeleted").GetBoolean());
        Assert.IsTrue(deleted.StructuredContent!.Value.TryGetProperty("elicitation", out _));
    }
}
