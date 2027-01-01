#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WebApiHttpException = Microsoft.PowerPlatform.Dataverse.Client.Exceptions.HttpOperationException;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
[DoNotParallelize]
public sealed class Mcp015RegressionTests
{
    [TestCleanup]
    public void Cleanup()
    {
        InteractiveConfirmation.DefaultTimeout = InteractiveConfirmation.DefaultConfirmationTimeout;
        InteractiveConfirmationContext.ClearCurrent();
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Accept2FA(
        string phrase,
        List<string>? order = null) =>
        (_, _) =>
        {
            order?.Add("confirm");
            return Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmEmptyRecycleBin"] = JsonDocument.Parse("true").RootElement,
                    ["confirmPhrase"] = JsonDocument.Parse(JsonSerializer.Serialize(phrase)).RootElement
                }
            });
        };

    private static FaultException<OrganizationServiceFault> CreateFault(int errorCode, string message) =>
        new(new OrganizationServiceFault { ErrorCode = errorCode, Message = message }, new FaultReason(message));

    private static WebApiHttpException NewWebApiException(HttpStatusCode statusCode, string reason, string content)
    {
        var exception = new WebApiHttpException($"Operation returned an invalid status code '{reason}'");
        var responseProperty = typeof(WebApiHttpException).GetProperty("Response")!;
        var wrapperType = responseProperty.PropertyType;
        var wrapper = Activator.CreateInstance(wrapperType, new HttpResponseMessage(statusCode), content);
        wrapperType.GetProperty("StatusCode")!.SetValue(wrapper, statusCode);
        wrapperType.GetProperty("ReasonPhrase")!.SetValue(wrapper, reason);
        wrapperType.GetProperty("Content")!.SetValue(wrapper, content);
        responseProperty.SetValue(exception, wrapper);
        return exception;
    }

    private static void WireSdkMessageRequestFields(FakeSdkClient fake, params (string Name, int FieldMask, bool Optional)[] fields)
    {
        var prev = fake.OnRetrieveMultiple;
        fake.OnRetrieveMultiple = query =>
        {
            if (query is FetchExpression fe && fe.Query.Contains("sdkmessagerequestfield", StringComparison.OrdinalIgnoreCase))
            {
                var ec = new EntityCollection();
                foreach (var f in fields)
                {
                    ec.Entities.Add(new Entity("sdkmessagerequestfield", Guid.NewGuid())
                    {
                        ["name"] = f.Name,
                        ["fieldmask"] = f.FieldMask,
                        ["optional"] = f.Optional
                    });
                }
                return ec;
            }
            return prev!(query);
        };
    }

    private static void WireRecycleBinAndSysAdmin(
        FakeSdkClient fake,
        bool isAdmin,
        Guid fixtureId,
        Func<bool> hasFixtureInBin)
    {
        var userId = Guid.NewGuid();
        var entityMeta = TestMetadata.Entity("abizt_mcp_fixture", "MCP Fixture", [TestMetadata.String("abizt_name", "Name")]);

        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
            Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesRequest => new Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = new[] { entityMeta } }
            },
            Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest => new Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = entityMeta }
            },
            _ => new OrganizationResponse()
        };

        fake.OnRetrieveMultiple = query =>
        {
            if (query is FetchExpression fe && fe.Query.Contains("datasource='bin'", StringComparison.OrdinalIgnoreCase))
            {
                var ec = new EntityCollection();
                if (hasFixtureInBin())
                {
                    ec.Entities.Add(new Entity("abizt_mcp_fixture", fixtureId)
                    {
                        ["abizt_mcp_fixtureid"] = fixtureId,
                        ["abizt_name"] = "D01 Fixture",
                        ["modifiedon"] = DateTime.UtcNow.AddMinutes(-5)
                    });
                }
                return ec;
            }

            if (query is FetchExpression roleFe && roleFe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase))
            {
                var roles = new EntityCollection();
                if (isAdmin)
                    roles.Entities.Add(new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" });
                else
                    roles.Entities.Add(new Entity("role", Guid.NewGuid()) { ["name"] = "Basic User" });
                return roles;
            }

            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "recyclebinconfig")
                {
                    var isOrgQuery = qe.Criteria.Conditions.Any(c =>
                        c.AttributeName == "name" && c.Operator == ConditionOperator.Equal);
                    if (isOrgQuery)
                    {
                        return new EntityCollection([
                            new Entity("recyclebinconfig", Guid.NewGuid())
                            {
                                ["name"] = "organization",
                                ["statecode"] = new OptionSetValue(0),
                                ["isreadyforrecyclebin"] = true,
                                ["cleanupintervalindays"] = 30
                            }
                        ]);
                    }
                    return new EntityCollection([
                        new Entity("recyclebinconfig", Guid.NewGuid()),
                        new Entity("recyclebinconfig", Guid.NewGuid())
                    ]);
                }

                if (qe.EntityName == "role")
                {
                    var ec = new EntityCollection();
                    if (isAdmin)
                        ec.Entities.Add(new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" });
                    else
                        ec.Entities.Add(new Entity("role", Guid.NewGuid()) { ["name"] = "Basic User" });
                    return ec;
                }
            }

            return new EntityCollection();
        };
    }

    [TestMethod]
    public async Task Mcp015_DeletedEmpty_UsesWebApiEmptyRecycleBin_AfterSysAdminAnd2FA_ReturnsDeletedCountAndElicitationTelemetry()
    {
        using var fake = new FakeSdkClient();
        var fixtureId = Guid.Parse("23b58478-f5f2-f111-a5ee-000d3a853fb1");
        var fixtureInBin = true;
        var order = new List<string>();
        var orgServiceEmptyCalled = false;

        WireRecycleBinAndSysAdmin(fake, isAdmin: true, fixtureId, () => fixtureInBin);
        var prevExecute = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
            {
                orgServiceEmptyCalled = true;
                throw CreateFault(unchecked((int)0x80040315), "Request not supported EmptyRecycleBin#2011/Organization.svc");
            }
            return prevExecute!(req);
        };

        var webApi = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApi.ExecuteWebRequest(
                HttpMethod.Post,
                "EmptyRecycleBin",
                "{}",
                A<Dictionary<string, List<string>>>._,
                "application/json",
                A<CancellationToken>._))
            .ReturnsLazily(() =>
            {
                order.Add("webapi_empty");
                fixtureInBin = false;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"DeletedCount":7}""", Encoding.UTF8, "application/json")
                };
            });

        var tool = new ManageDeletedRecordsTool(
            fake.Client,
            new McpDryRunOptions { DryRun = false },
            new McpExecutionContext(false),
            webApi)
        {
            EnvironmentLabel = "default",
            AskUser = Accept2FA("EMPTY_RECYCLE_BIN", order)
        };

        CallToolResult emptyResult;
        using (InteractiveConfirmationContext.Begin())
        {
            emptyResult = await tool.manage_deleted_records_async(action: "empty");
        }

        Assert.IsFalse(emptyResult.IsError == true, Text(emptyResult));
        CollectionAssert.AreEqual(new[] { "confirm", "webapi_empty" }, order);
        Assert.IsFalse(orgServiceEmptyCalled, "Should not invoke Organization Service when Web API succeeds.");

        var structured = emptyResult.StructuredContent!.Value;
        Assert.AreEqual("empty", structured.GetProperty("action").GetString());
        Assert.AreEqual("emptied", structured.GetProperty("status").GetString());
        Assert.IsTrue(structured.GetProperty("executed").GetBoolean());
        Assert.IsTrue(structured.GetProperty("supported").GetBoolean());
        Assert.AreEqual("webapi", structured.GetProperty("transport").GetString());
        Assert.AreEqual(7, structured.GetProperty("deletedCount").GetInt32());

        Assert.IsTrue(structured.TryGetProperty("elicitation", out var elicitation));
        Assert.AreEqual("accepted", elicitation.GetProperty("decision").GetString());
        Assert.AreEqual("confirmEmptyRecycleBin", elicitation.GetProperty("confirmedField").GetString());
        Assert.AreEqual("confirmPhrase", elicitation.GetProperty("requiredTextField").GetString());
        Assert.IsTrue(elicitation.GetProperty("requiredTextMatched").GetBoolean());
        var respondedAt = DateTimeOffset.Parse(elicitation.GetProperty("respondedAtUtc").GetString()!);
        var mutationStartedAt = DateTimeOffset.Parse(elicitation.GetProperty("mutationStartedAtUtc").GetString()!);
        Assert.IsTrue(respondedAt <= mutationStartedAt);

        // Soft-deleted fixture is no longer in Recycle Bin
        var detailAfter = await tool.manage_deleted_records_async(
            action: "detail",
            entity_name: "abizt_mcp_fixture",
            record_id: fixtureId.ToString());
        Assert.IsFalse(detailAfter.IsError == true, Text(detailAfter));
        Assert.IsTrue(detailAfter.StructuredContent!.Value.GetProperty("notFound").GetBoolean());
    }

    [TestMethod]
    public async Task Mcp015_DeletedEmpty_WhenDataverseDoesNotSupportEmptyRecycleBin_ReturnsUnsupportedPreservesDataAndElicitationTelemetry()
    {
        using var fake = new FakeSdkClient();
        var fixtureId = Guid.Parse("23b58478-f5f2-f111-a5ee-000d3a853fb1");
        var fixtureInBin = true;

        WireRecycleBinAndSysAdmin(fake, isAdmin: true, fixtureId, () => fixtureInBin);
        var prevExecute = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
                throw CreateFault(unchecked((int)0x80040315), "Request not supported EmptyRecycleBin#2011/Organization.svc");
            return prevExecute!(req);
        };

        var webApi = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApi.ExecuteWebRequest(
                HttpMethod.Post,
                "EmptyRecycleBin",
                "{}",
                A<Dictionary<string, List<string>>>._,
                "application/json",
                A<CancellationToken>._))
            .Returns(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent(
                    """{"error":{"code":"0x80060888","message":"Resource not found for the segment 'EmptyRecycleBin'."}}""",
                    Encoding.UTF8,
                    "application/json")
            });

        var tool = new ManageDeletedRecordsTool(
            fake.Client,
            new McpDryRunOptions { DryRun = false },
            new McpExecutionContext(false),
            webApi)
        {
            EnvironmentLabel = "default",
            AskUser = Accept2FA("EMPTY_RECYCLE_BIN")
        };

        CallToolResult emptyResult;
        using (InteractiveConfirmationContext.Begin())
        {
            emptyResult = await tool.manage_deleted_records_async(action: "empty");
        }

        Assert.IsTrue(emptyResult.IsError == true);
        var text = Text(emptyResult);
        StringAssert.Contains(text, "not supported");
        StringAssert.Contains(text, "preserved");

        var structured = emptyResult.StructuredContent!.Value;
        Assert.AreEqual("empty", structured.GetProperty("action").GetString());
        Assert.AreEqual("unsupported", structured.GetProperty("status").GetString());
        Assert.IsFalse(structured.GetProperty("executed").GetBoolean());
        Assert.IsFalse(structured.GetProperty("supported").GetBoolean());
        Assert.AreEqual("dataverse_empty_recycle_bin_unsupported", structured.GetProperty("reason").GetString());
        Assert.AreEqual("0x80040315", structured.GetProperty("dataverseErrorCode").GetString());
        StringAssert.Contains(structured.GetProperty("dataverseMessage").GetString()!, "EmptyRecycleBin");

        Assert.IsTrue(structured.TryGetProperty("elicitation", out var elicitation), "Unsupported result must preserve Elicitation telemetry.");
        Assert.AreEqual("accepted", elicitation.GetProperty("decision").GetString());
        Assert.AreEqual("confirmEmptyRecycleBin", elicitation.GetProperty("confirmedField").GetString());
        Assert.IsTrue(elicitation.GetProperty("requiredTextMatched").GetBoolean());
        Assert.IsFalse(string.IsNullOrWhiteSpace(elicitation.GetProperty("requestId").GetString()));
        Assert.IsTrue(elicitation.TryGetProperty("mutationStartedAtUtc", out _));

        // Data in Recycle Bin remains intact and follow-up non-elicited call does not leak elicitation
        var detailAfter = await tool.manage_deleted_records_async(
            action: "detail",
            entity_name: "abizt_mcp_fixture",
            record_id: fixtureId.ToString());
        Assert.IsFalse(detailAfter.IsError == true, Text(detailAfter));
        Assert.AreEqual(fixtureId.ToString(), detailAfter.StructuredContent!.Value.GetProperty("recordId").GetString());
        Assert.IsFalse(detailAfter.StructuredContent!.Value.TryGetProperty("elicitation", out _));
    }

    [TestMethod]
    public async Task Mcp015_DeletedEmpty_WhenOrgServiceThrows0x80040315WithoutWebApi_ReturnsUnsupportedWithElicitationTelemetry()
    {
        using var fake = new FakeSdkClient();
        var fixtureId = Guid.NewGuid();
        WireRecycleBinAndSysAdmin(fake, isAdmin: true, fixtureId, () => true);
        var prevExecute = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
                throw CreateFault(unchecked((int)0x80040315), "Request not supported EmptyRecycleBin#2011/Organization.svc");
            return prevExecute!(req);
        };

        var tool = new ManageDeletedRecordsTool(
            fake.Client,
            new McpDryRunOptions { DryRun = false },
            new McpExecutionContext(false),
            null)
        {
            EnvironmentLabel = "default",
            AskUser = Accept2FA("EMPTY_RECYCLE_BIN")
        };

        CallToolResult result;
        using (InteractiveConfirmationContext.Begin())
        {
            result = await tool.manage_deleted_records_async(action: "empty");
        }

        Assert.IsTrue(result.IsError == true);
        var structured = result.StructuredContent!.Value;
        Assert.AreEqual("unsupported", structured.GetProperty("status").GetString());
        Assert.IsFalse(structured.GetProperty("executed").GetBoolean());
        Assert.IsFalse(structured.GetProperty("supported").GetBoolean());
        Assert.AreEqual("0x80040315", structured.GetProperty("dataverseErrorCode").GetString());
        Assert.IsTrue(structured.TryGetProperty("elicitation", out var elicitation));
        Assert.AreEqual("accepted", elicitation.GetProperty("decision").GetString());
    }

    [TestMethod]
    public async Task Mcp015_PostConfirmationDataverseErrors_PreserveElicitationTelemetry_AndWebApi403DoesNotFallback()
    {
        // Case 1: Web API 403 Forbidden -> must NOT fall back to Org Service, must preserve elicitation
        using (var fake = new FakeSdkClient())
        {
            var orgServiceEmptyCalled = false;
            WireRecycleBinAndSysAdmin(fake, isAdmin: true, Guid.NewGuid(), () => true);
            var prevExecute = fake.OnExecute;
            fake.OnExecute = req =>
            {
                if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
                    orgServiceEmptyCalled = true;
                return prevExecute!(req);
            };

            var webApi = A.Fake<IWebApiExecutor>();
            A.CallTo(() => webApi.ExecuteWebRequest(
                    HttpMethod.Post, "EmptyRecycleBin", "{}", A<Dictionary<string, List<string>>>._, "application/json", A<CancellationToken>._))
                .Returns(new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StringContent("""{"error":{"code":"0x80040220","message":"Principal user lacks privilege."}}""", Encoding.UTF8, "application/json")
                });

            var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), webApi)
            {
                EnvironmentLabel = "default",
                AskUser = Accept2FA("EMPTY_RECYCLE_BIN")
            };

            CallToolResult forbiddenResult;
            using (InteractiveConfirmationContext.Begin())
            {
                forbiddenResult = await tool.manage_deleted_records_async(action: "empty");
            }

            Assert.IsTrue(forbiddenResult.IsError == true);
            Assert.IsFalse(orgServiceEmptyCalled, "Non-unsupported HTTP 403 must not fall back to Organization Service.");
            StringAssert.Contains(Text(forbiddenResult), "[Elicitation]");
            var structured = forbiddenResult.StructuredContent!.Value;
            Assert.IsTrue(structured.TryGetProperty("elicitation", out var elicitation));
            Assert.AreEqual("accepted", elicitation.GetProperty("decision").GetString());
            Assert.AreEqual("confirmEmptyRecycleBin", elicitation.GetProperty("confirmedField").GetString());
        }

        // Case 2: Unhandled Dataverse fault via ThrowExceptionFriendly after confirmation -> preserves elicitation
        using (var fake = new FakeSdkClient())
        {
            WireRecycleBinAndSysAdmin(fake, isAdmin: true, Guid.NewGuid(), () => true);
            var prevExecute = fake.OnExecute;
            fake.OnExecute = req =>
            {
                if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
                    throw CreateFault(unchecked((int)0x80040220), "Principal user is missing prvDelete privilege.");
                return prevExecute!(req);
            };

            var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null)
            {
                EnvironmentLabel = "default",
                AskUser = Accept2FA("EMPTY_RECYCLE_BIN")
            };

            CallToolResult faultResult;
            using (InteractiveConfirmationContext.Begin())
            {
                faultResult = await tool.manage_deleted_records_async(action: "empty");
            }

            Assert.IsTrue(faultResult.IsError == true);
            StringAssert.Contains(Text(faultResult), "[Elicitation]");
            var structured = faultResult.StructuredContent!.Value;
            Assert.IsTrue(structured.TryGetProperty("elicitation", out var elicitation));
            Assert.AreEqual("accepted", elicitation.GetProperty("decision").GetString());
            Assert.IsTrue(elicitation.TryGetProperty("mutationStartedAtUtc", out _));

            // Subsequent non-elicited call must not inherit elicitation
            var statusResult = await tool.manage_deleted_records_async(action: "status");
            Assert.IsFalse(statusResult.StructuredContent!.Value.TryGetProperty("elicitation", out _));
        }
    }

    [TestMethod]
    public async Task Mcp015_DeletedEmpty_PreservesOrgWideSysAdminAnd2FAGuardsWithoutCallingWebApi()
    {
        using var fake = new FakeSdkClient();
        WireRecycleBinAndSysAdmin(fake, isAdmin: false, Guid.NewGuid(), () => true);

        var webApiCalled = false;
        var webApi = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApi.ExecuteWebRequest(
                A<HttpMethod>._, A<string>._, A<string>._, A<Dictionary<string, List<string>>>._, A<string>._, A<CancellationToken>._))
            .ReturnsLazily(() =>
            {
                webApiCalled = true;
                return new HttpResponseMessage(HttpStatusCode.OK);
            });

        var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), webApi)
        {
            EnvironmentLabel = "default",
            AskUser = Accept2FA("WRONG_PHRASE")
        };

        // 1. Org-wide guard rejects entity_name
        var scopedErr = await tool.manage_deleted_records_async(action: "empty", entity_name: "abizt_mcp_fixture");
        Assert.IsTrue(scopedErr.IsError == true);
        StringAssert.Contains(Text(scopedErr), "Omit entity_name and record_id");

        // 2. SysAdmin guard blocks non-admin
        var nonAdminErr = await tool.manage_deleted_records_async(action: "empty");
        Assert.IsTrue(nonAdminErr.IsError == true);
        StringAssert.Contains(Text(nonAdminErr), "System Administrator");

        // 3. Wrong 2FA phrase blocks execution
        WireRecycleBinAndSysAdmin(fake, isAdmin: true, Guid.NewGuid(), () => true);
        var mismatch = await tool.manage_deleted_records_async(action: "empty");
        Assert.AreEqual("confirmation_text_mismatch", mismatch.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(webApiCalled, "EmptyRecycleBin must never be called unless org-wide, SysAdmin, and 2FA all pass.");
    }

    // =========================================================================
    // Real MCP JSON-RPC transport harness (McpClient <-> McpServer over pipe)
    // Reproduces & verifies A12 Elicitation flow end-to-end with simulated Dataverse
    // =========================================================================

    private static async Task<CallToolResult> RunA12OverRealMcpTransportAsync(
        bool isAdmin,
        Func<ElicitRequestParams?, CancellationToken, ValueTask<ElicitResult>> clientElicitationHandler,
        Action<int, int>? assertCountsBeforeReturn = null,
        Func<McpClient, CancellationToken, Task>? afterFirstCall = null)
    {
        using var fake = new FakeSdkClient();
        var fixtureId = Guid.Parse("23b58478-f5f2-f111-a5ee-000d3a853fb1");
        var fixtureInBin = true;
        var dataverseEmptyCalls = 0;

        WireRecycleBinAndSysAdmin(fake, isAdmin, fixtureId, () => fixtureInBin);

        var webApi = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApi.ExecuteWebRequest(
                HttpMethod.Post,
                "EmptyRecycleBin",
                "{}",
                A<Dictionary<string, List<string>>>._,
                "application/json",
                A<CancellationToken>._))
            .ReturnsLazily(() =>
            {
                Interlocked.Increment(ref dataverseEmptyCalls);
                fixtureInBin = false;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"DeletedCount":1}""", Encoding.UTF8, "application/json")
                };
            });

        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://union-mcp-test.crm5.dynamics.com"));
        var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, connInfo, webApi, null);
        var resolver = A.Fake<IMcpConnectionResolver>();
        A.CallTo(() => resolver.ResolveAsync(A<string?>._, A<CancellationToken>._)).Returns(Task.FromResult(bundle));
        var router = new ManageDataTool(resolver);

        using var testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pipeName = "devkit-a12-" + Guid.NewGuid().ToString("N");
        using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(serverPipe.WaitForConnectionAsync(testTimeout.Token), clientPipe.ConnectAsync(testTimeout.Token));

        var elicitationRequestsReceived = 0;
        await using var server = McpServer.Create(new StreamServerTransport(serverPipe, serverPipe), new McpServerOptions
        {
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers
            {
                CallToolHandler = async (context, token) =>
                {
                    using var confirmationScope = InteractiveConfirmationContext.Begin();
                    return await router.InvokeAsync(
                        server: context.Server,
                        resource: "deleted",
                        action: "empty",
                        env: "default",
                        cancellationToken: token).ConfigureAwait(false);
                }
            }
        });

        var serverRun = server.RunAsync(testTimeout.Token);
        try
        {
            await using var client = await McpClient.CreateAsync(new StreamClientTransport(clientPipe, clientPipe), new McpClientOptions
            {
                Capabilities = new ClientCapabilities { Elicitation = new ElicitationCapability { Form = new() } },
                Handlers = new McpClientHandlers
                {
                    ElicitationHandler = async (request, ct) =>
                    {
                        Interlocked.Increment(ref elicitationRequestsReceived);
                        Assert.AreEqual(0, Volatile.Read(ref dataverseEmptyCalls), "Dataverse must NOT be called before Elicitation responds.");
                        return await clientElicitationHandler(request, ct).ConfigureAwait(false);
                    }
                }
            }, cancellationToken: testTimeout.Token);

            var result = await client.CallToolAsync("manage_data", cancellationToken: testTimeout.Token);
            assertCountsBeforeReturn?.Invoke(elicitationRequestsReceived, dataverseEmptyCalls);
            if (afterFirstCall != null)
                await afterFirstCall(client, testTimeout.Token).ConfigureAwait(false);
            return result;
        }
        finally
        {
            await testTimeout.CancelAsync();
            try { await serverRun; } catch (OperationCanceledException) { }
        }
    }

    [TestMethod]
    public async Task Mcp015_TransportHarness_AcceptBeforeDeadline_MatchesCodexPayload_AndCallsDataverseOnce()
    {
        Assert.IsTrue(
            InteractiveConfirmation.DefaultConfirmationTimeout >= TimeSpan.FromMinutes(10),
            "Default confirmation timeout must give real desktop users >= 10 minutes to respond.");

        var result = await RunA12OverRealMcpTransportAsync(
            isAdmin: true,
            clientElicitationHandler: (request, _) =>
            {
                Assert.IsNotNull(request);
                Assert.AreEqual("form", request.Mode);
                Assert.IsNotNull(request.RequestedSchema);
                Assert.IsTrue(request.RequestedSchema.Properties.ContainsKey("confirmEmptyRecycleBin"));
                Assert.IsTrue(request.RequestedSchema.Properties.ContainsKey("confirmPhrase"));
                CollectionAssert.Contains(request.RequestedSchema.Required!.ToList(), "confirmEmptyRecycleBin");
                CollectionAssert.Contains(request.RequestedSchema.Required!.ToList(), "confirmPhrase");

                return ValueTask.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        ["confirmEmptyRecycleBin"] = JsonDocument.Parse("true").RootElement,
                        ["confirmPhrase"] = JsonDocument.Parse("\"EMPTY_RECYCLE_BIN\"").RootElement
                    }
                });
            },
            assertCountsBeforeReturn: (elicitCount, dvCalls) =>
            {
                Assert.AreEqual(1, elicitCount);
                Assert.AreEqual(1, dvCalls, "Simulated Dataverse EmptyRecycleBin must be called exactly once after acceptance.");
            });

        Assert.IsFalse(result.IsError == true, Text(result));
        var structured = result.StructuredContent!.Value;
        Assert.AreEqual("emptied", structured.GetProperty("status").GetString());
        Assert.IsTrue(structured.GetProperty("executed").GetBoolean());
        Assert.AreEqual(1, structured.GetProperty("deletedCount").GetInt32());

        var elicitation = structured.GetProperty("elicitation");
        Assert.AreEqual("accepted", elicitation.GetProperty("decision").GetString());
        Assert.AreEqual("form", elicitation.GetProperty("mode").GetString());
        Assert.AreEqual("confirmEmptyRecycleBin", elicitation.GetProperty("confirmedField").GetString());
        Assert.AreEqual("confirmPhrase", elicitation.GetProperty("requiredTextField").GetString());
        Assert.IsTrue(elicitation.GetProperty("requiredTextMatched").GetBoolean());
        var respondedAt = DateTimeOffset.Parse(elicitation.GetProperty("respondedAtUtc").GetString()!);
        var mutationStartedAt = DateTimeOffset.Parse(elicitation.GetProperty("mutationStartedAtUtc").GetString()!);
        Assert.IsTrue(respondedAt <= mutationStartedAt);
    }

    [TestMethod]
    public async Task Mcp015_TransportHarness_DeclineCancelMismatchTimeoutAndNonAdmin_NeverCallDataverse()
    {
        // 1. Decline -> confirmation_declined, 0 Dataverse calls
        var declined = await RunA12OverRealMcpTransportAsync(
            isAdmin: true,
            clientElicitationHandler: (_, _) => ValueTask.FromResult(new ElicitResult { Action = "decline" }),
            assertCountsBeforeReturn: (elicitCount, dvCalls) =>
            {
                Assert.AreEqual(1, elicitCount);
                Assert.AreEqual(0, dvCalls);
            });
        Assert.AreEqual("confirmation_declined", declined.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(declined.StructuredContent!.Value.GetProperty("executed").GetBoolean());

        // 2. Cancel -> confirmation_declined, 0 Dataverse calls
        var cancelled = await RunA12OverRealMcpTransportAsync(
            isAdmin: true,
            clientElicitationHandler: (_, _) => ValueTask.FromResult(new ElicitResult { Action = "cancel" }),
            assertCountsBeforeReturn: (elicitCount, dvCalls) =>
            {
                Assert.AreEqual(1, elicitCount);
                Assert.AreEqual(0, dvCalls);
            });
        Assert.AreEqual("confirmation_declined", cancelled.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(cancelled.StructuredContent!.Value.GetProperty("executed").GetBoolean());

        // 3. Wrong 2FA phrase -> confirmation_text_mismatch, 0 Dataverse calls
        var wrongText = await RunA12OverRealMcpTransportAsync(
            isAdmin: true,
            clientElicitationHandler: (_, _) => ValueTask.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmEmptyRecycleBin"] = JsonDocument.Parse("true").RootElement,
                    ["confirmPhrase"] = JsonDocument.Parse("\"WRONG_PHRASE\"").RootElement
                }
            }),
            assertCountsBeforeReturn: (elicitCount, dvCalls) =>
            {
                Assert.AreEqual(1, elicitCount);
                Assert.AreEqual(0, dvCalls);
            });
        Assert.AreEqual("confirmation_text_mismatch", wrongText.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(wrongText.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.IsFalse(wrongText.StructuredContent!.Value.GetProperty("elicitation").GetProperty("requiredTextMatched").GetBoolean());

        // 4. Late response after DevKit timeout (exact Codex Desktop symptom) -> confirmation_timeout, 0 Dataverse calls,
        //    and a follow-up request on the SAME MCP session still works cleanly without semaphore deadlock.
        InteractiveConfirmation.DefaultTimeout = TimeSpan.FromMilliseconds(80);
        var attempt = 0;
        var timedOut = await RunA12OverRealMcpTransportAsync(
            isAdmin: true,
            clientElicitationHandler: async (_, _) =>
            {
                var current = Interlocked.Increment(ref attempt);
                if (current == 1)
                    await Task.Delay(250).ConfigureAwait(false);
                return new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        ["confirmEmptyRecycleBin"] = JsonDocument.Parse("true").RootElement,
                        ["confirmPhrase"] = JsonDocument.Parse("\"EMPTY_RECYCLE_BIN\"").RootElement
                    }
                };
            },
            assertCountsBeforeReturn: (elicitCount, dvCalls) =>
            {
                Assert.AreEqual(1, elicitCount);
                Assert.AreEqual(0, dvCalls, "Timed-out confirmation must never invoke Dataverse.");
            },
            afterFirstCall: async (client, ct) =>
            {
                // Restore normal timeout and verify session recovers cleanly after a late response
                InteractiveConfirmation.DefaultTimeout = InteractiveConfirmation.DefaultConfirmationTimeout;
                await Task.Delay(300, ct).ConfigureAwait(false);
                var second = await client.CallToolAsync("manage_data", cancellationToken: ct);
                Assert.IsFalse(second.IsError == true, Text(second));
                Assert.AreEqual("emptied", second.StructuredContent!.Value.GetProperty("status").GetString());
                Assert.IsTrue(second.StructuredContent!.Value.GetProperty("elicitation").GetProperty("requiredTextMatched").GetBoolean());
            });
        Assert.AreEqual("confirmation_timeout", timedOut.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(timedOut.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.AreEqual("timeout", timedOut.StructuredContent!.Value.GetProperty("elicitation").GetProperty("rawOutcome").GetString());
        Assert.IsTrue(timedOut.StructuredContent!.Value.GetProperty("elicitation").TryGetProperty("timeoutSeconds", out _));

        // 5. Non-SysAdmin -> rejected before Elicitation opens, 0 elicitation calls, 0 Dataverse calls
        InteractiveConfirmation.DefaultTimeout = InteractiveConfirmation.DefaultConfirmationTimeout;
        var nonAdmin = await RunA12OverRealMcpTransportAsync(
            isAdmin: false,
            clientElicitationHandler: (_, _) => ValueTask.FromResult(new ElicitResult { Action = "accept" }),
            assertCountsBeforeReturn: (elicitCount, dvCalls) =>
            {
                Assert.AreEqual(0, elicitCount, "Non-SysAdmin must fail before opening Elicitation.");
                Assert.AreEqual(0, dvCalls);
            });
        Assert.IsTrue(nonAdmin.IsError == true);
        StringAssert.Contains(Text(nonAdmin), "System Administrator");
    }

    // =========================================================================
    // MCP-015 Part 3: Web API contract, UNION-MCP 405/0x8004023b/Unknown field: Scope,
    // public Scope contract, 0x80061113 feature-disabled, and contract-mismatch diagnostics
    // =========================================================================

    [TestMethod]
    public async Task Mcp015_UnionMcp405UnknownFieldScope_WithFieldMask4_ClassifiesAsUnsupportedPreservesFixtureAndElicitation()
    {
        using var fake = new FakeSdkClient();
        var fixtureId = Guid.Parse("23b58478-f5f2-f111-a5ee-000d3a853fb1");
        var fixtureInBin = true;
        var orgServiceEmptyCalled = false;

        WireRecycleBinAndSysAdmin(fake, isAdmin: true, fixtureId, () => fixtureInBin);
        // Exact UNION-MCP metadata: Scope exists on api/data with fieldmask=4 (hidden from CSDL)
        WireSdkMessageRequestFields(fake, ("Scope", 4, true));

        var prevExecute = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
            {
                orgServiceEmptyCalled = true;
                throw CreateFault(unchecked((int)0x80040315), "Request not supported EmptyRecycleBin#2011/Organization.svc");
            }
            return prevExecute!(req);
        };

        string? capturedPayload = null;
        var webApi = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApi.ExecuteWebRequest(
                HttpMethod.Post,
                "EmptyRecycleBin",
                A<string>._,
                A<Dictionary<string, List<string>>>._,
                "application/json",
                A<CancellationToken>._))
            .Invokes(call => capturedPayload = call.GetArgument<string>(2))
            .Throws(() => NewWebApiException(
                HttpStatusCode.MethodNotAllowed,
                "Method Not Allowed",
                """{"error":{"code":"0x8004023b","message":"Unknown field: Scope"}}"""));

        var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), webApi)
        {
            EnvironmentLabel = "default",
            AskUser = Accept2FA("EMPTY_RECYCLE_BIN")
        };

        CallToolResult result;
        using (InteractiveConfirmationContext.Begin())
        {
            result = await tool.manage_deleted_records_async(action: "empty");
        }

        Assert.AreEqual("{}", capturedPayload, "When Scope has fieldmask=4 (hidden from CSDL), DevKit must send {} per published CSDL.");
        Assert.IsTrue(orgServiceEmptyCalled, "Should verify Organization Service fallback before reporting unsupported.");
        Assert.IsTrue(result.IsError == true);

        var structured = result.StructuredContent!.Value;
        Assert.AreEqual("empty", structured.GetProperty("action").GetString());
        Assert.AreEqual("unsupported", structured.GetProperty("status").GetString());
        Assert.IsFalse(structured.GetProperty("executed").GetBoolean());
        Assert.IsFalse(structured.GetProperty("supported").GetBoolean());
        Assert.AreEqual("dataverse_empty_recycle_bin_unsupported", structured.GetProperty("reason").GetString());
        Assert.AreEqual(405, structured.GetProperty("httpStatusCode").GetInt32());
        Assert.AreEqual("POST", structured.GetProperty("requestMethod").GetString());
        Assert.AreEqual("EmptyRecycleBin", structured.GetProperty("requestUrl").GetString());
        Assert.AreEqual("{}", structured.GetProperty("requestPayload").GetString());
        Assert.AreEqual("0x80040315", structured.GetProperty("dataverseErrorCode").GetString());
        StringAssert.Contains(structured.GetProperty("dataverseMessage").GetString()!, "Unknown field: Scope");
        StringAssert.Contains(structured.GetProperty("dataverseMessage").GetString()!, "EmptyRecycleBin#2011/Organization.svc");

        Assert.IsTrue(structured.TryGetProperty("elicitation", out var elicitation));
        Assert.AreEqual("accepted", elicitation.GetProperty("decision").GetString());
        Assert.IsTrue(elicitation.GetProperty("requiredTextMatched").GetBoolean());
        Assert.IsTrue(elicitation.TryGetProperty("mutationStartedAtUtc", out _));

        // Fixture D01 remains intact in Recycle Bin
        var detailAfter = await tool.manage_deleted_records_async(
            action: "detail",
            entity_name: "abizt_mcp_fixture",
            record_id: fixtureId.ToString());
        Assert.IsFalse(detailAfter.IsError == true, Text(detailAfter));
        Assert.AreEqual(fixtureId.ToString(), detailAfter.StructuredContent!.Value.GetProperty("recordId").GetString());
    }

    [TestMethod]
    public async Task Mcp015_WhenEnvironmentExposesPublicScopeParameter_SendsOrgScopePayloadAndPurgesFixture()
    {
        using var fake = new FakeSdkClient();
        var fixtureId = Guid.Parse("23b58478-f5f2-f111-a5ee-000d3a853fb1");
        var fixtureInBin = true;

        WireRecycleBinAndSysAdmin(fake, isAdmin: true, fixtureId, () => fixtureInBin);
        // Public Scope parameter (fieldmask=0 -> exposed in CSDL <Action Name="EmptyRecycleBin">)
        WireSdkMessageRequestFields(fake, ("Scope", 0, true));

        string? capturedPayload = null;
        var webApi = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApi.ExecuteWebRequest(
                HttpMethod.Post,
                "EmptyRecycleBin",
                A<string>._,
                A<Dictionary<string, List<string>>>._,
                "application/json",
                A<CancellationToken>._))
            .ReturnsLazily(call =>
            {
                capturedPayload = call.GetArgument<string>(2);
                fixtureInBin = false;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"DeletedCount":3}""", Encoding.UTF8, "application/json")
                };
            });

        var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), webApi)
        {
            EnvironmentLabel = "default",
            AskUser = Accept2FA("EMPTY_RECYCLE_BIN")
        };

        CallToolResult result;
        using (InteractiveConfirmationContext.Begin())
        {
            result = await tool.manage_deleted_records_async(action: "empty");
        }

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("""{"Scope":"Org"}""", capturedPayload, "When Scope is published in CSDL (fieldmask=0), DevKit must send {\"Scope\":\"Org\"}.");

        var structured = result.StructuredContent!.Value;
        Assert.AreEqual("emptied", structured.GetProperty("status").GetString());
        Assert.IsTrue(structured.GetProperty("executed").GetBoolean());
        Assert.IsTrue(structured.GetProperty("supported").GetBoolean());
        Assert.AreEqual("webapi", structured.GetProperty("transport").GetString());
        Assert.AreEqual("""{"Scope":"Org"}""", structured.GetProperty("requestPayload").GetString());
        Assert.AreEqual(3, structured.GetProperty("deletedCount").GetInt32());
        Assert.AreEqual("accepted", structured.GetProperty("elicitation").GetProperty("decision").GetString());

        // Fixture D01 is absent from Recycle Bin after approved purge
        var detailAfter = await tool.manage_deleted_records_async(
            action: "detail",
            entity_name: "abizt_mcp_fixture",
            record_id: fixtureId.ToString());
        Assert.IsTrue(detailAfter.StructuredContent!.Value.GetProperty("notFound").GetBoolean());
    }

    [TestMethod]
    public async Task Mcp015_WhenFeatureDisabled0x80061113_ReturnsUnsupportedPreservingDataAndElicitation()
    {
        using var fake = new FakeSdkClient();
        var fixtureId = Guid.Parse("23b58478-f5f2-f111-a5ee-000d3a853fb1");
        WireRecycleBinAndSysAdmin(fake, isAdmin: true, fixtureId, () => true);

        var prevExecute = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
                throw CreateFault(unchecked((int)0x80040315), "Request not supported EmptyRecycleBin#2011/Organization.svc");
            return prevExecute!(req);
        };

        var webApi = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApi.ExecuteWebRequest(
                HttpMethod.Post, "EmptyRecycleBin", "{}", A<Dictionary<string, List<string>>>._, "application/json", A<CancellationToken>._))
            .Throws(() => NewWebApiException(
                HttpStatusCode.BadRequest,
                "Bad Request",
                """{"error":{"code":"0x80061113","message":"This operation couldn't be completed because this feature isn't enabled for your organization."}}"""));

        var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), webApi)
        {
            EnvironmentLabel = "default",
            AskUser = Accept2FA("EMPTY_RECYCLE_BIN")
        };

        CallToolResult result;
        using (InteractiveConfirmationContext.Begin())
        {
            result = await tool.manage_deleted_records_async(action: "empty");
        }

        Assert.IsTrue(result.IsError == true);
        var structured = result.StructuredContent!.Value;
        Assert.AreEqual("unsupported", structured.GetProperty("status").GetString());
        Assert.IsFalse(structured.GetProperty("executed").GetBoolean());
        Assert.IsFalse(structured.GetProperty("supported").GetBoolean());
        Assert.AreEqual(400, structured.GetProperty("httpStatusCode").GetInt32());
        Assert.AreEqual("accepted", structured.GetProperty("elicitation").GetProperty("decision").GetString());
    }

    [TestMethod]
    public async Task Mcp015_ContractMismatchErrors_AreNotMisclassifiedAsUnsupported_AndPreserveDiagnosticsAndElicitation()
    {
        // Case 1: OData 400 / 0x80048d19 undeclared payload parameter -> contract_mismatch, no OrgService fallback
        using (var fake = new FakeSdkClient())
        {
            var orgServiceEmptyCalled = false;
            WireRecycleBinAndSysAdmin(fake, isAdmin: true, Guid.NewGuid(), () => true);
            WireSdkMessageRequestFields(fake, ("Scope", 0, true));
            var prevExecute = fake.OnExecute;
            fake.OnExecute = req =>
            {
                if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
                    orgServiceEmptyCalled = true;
                return prevExecute!(req);
            };

            var webApi = A.Fake<IWebApiExecutor>();
            A.CallTo(() => webApi.ExecuteWebRequest(
                    HttpMethod.Post, "EmptyRecycleBin", """{"Scope":"Org"}""", A<Dictionary<string, List<string>>>._, "application/json", A<CancellationToken>._))
                .Throws(() => NewWebApiException(
                    HttpStatusCode.BadRequest,
                    "Bad Request",
                    """{"error":{"code":"0x80048d19","message":"Error identified in Payload provided by the user ----> The parameter 'Scope' in the request payload is not a valid parameter for the operation 'EmptyRecycleBin'."}}"""));

            var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), webApi)
            {
                EnvironmentLabel = "default",
                AskUser = Accept2FA("EMPTY_RECYCLE_BIN")
            };

            CallToolResult result;
            using (InteractiveConfirmationContext.Begin())
            {
                result = await tool.manage_deleted_records_async(action: "empty");
            }

            Assert.IsTrue(result.IsError == true);
            Assert.IsFalse(orgServiceEmptyCalled, "Contract mismatch 400/0x80048d19 must NOT fall back to Organization Service.");
            StringAssert.Contains(Text(result), "[Elicitation]");

            var structured = result.StructuredContent!.Value;
            Assert.IsTrue(structured.TryGetProperty("details", out var details));
            Assert.AreEqual("contract_mismatch", details.GetProperty("errorCategory").GetString());
            Assert.IsFalse(details.GetProperty("executed").GetBoolean());
            Assert.AreEqual("POST", details.GetProperty("requestMethod").GetString());
            Assert.AreEqual("EmptyRecycleBin", details.GetProperty("requestUrl").GetString());
            Assert.AreEqual("""{"Scope":"Org"}""", details.GetProperty("requestPayload").GetString());
            Assert.AreEqual(400, details.GetProperty("httpStatusCode").GetInt32());
            Assert.AreEqual("0x80048d19", details.GetProperty("errorCode").GetString());
            StringAssert.Contains(details.GetProperty("responseBody").GetString()!, "not a valid parameter");
            Assert.AreEqual("accepted", structured.GetProperty("elicitation").GetProperty("decision").GetString());
        }

        // Case 2: 405 / 0x8004023b Unknown field: Scope WHEN client DID send {"Scope":"Org"} -> contract_mismatch (NOT unsupported)
        using (var fake = new FakeSdkClient())
        {
            var orgServiceEmptyCalled = false;
            WireRecycleBinAndSysAdmin(fake, isAdmin: true, Guid.NewGuid(), () => true);
            WireSdkMessageRequestFields(fake, ("Scope", 0, true));
            var prevExecute = fake.OnExecute;
            fake.OnExecute = req =>
            {
                if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
                    orgServiceEmptyCalled = true;
                return prevExecute!(req);
            };

            var webApi = A.Fake<IWebApiExecutor>();
            A.CallTo(() => webApi.ExecuteWebRequest(
                    HttpMethod.Post, "EmptyRecycleBin", """{"Scope":"Org"}""", A<Dictionary<string, List<string>>>._, "application/json", A<CancellationToken>._))
                .Throws(() => NewWebApiException(
                    HttpStatusCode.MethodNotAllowed,
                    "Method Not Allowed",
                    """{"error":{"code":"0x8004023b","message":"Unknown field: Scope"}}"""));

            var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), webApi)
            {
                EnvironmentLabel = "default",
                AskUser = Accept2FA("EMPTY_RECYCLE_BIN")
            };

            CallToolResult result;
            using (InteractiveConfirmationContext.Begin())
            {
                result = await tool.manage_deleted_records_async(action: "empty");
            }

            Assert.IsTrue(result.IsError == true);
            Assert.IsFalse(orgServiceEmptyCalled, "405 Unknown field: Scope when Scope WAS sent is a contract error, not unsupported.");
            var details = result.StructuredContent!.Value.GetProperty("details");
            Assert.AreEqual("contract_mismatch", details.GetProperty("errorCategory").GetString());
            Assert.AreEqual(405, details.GetProperty("httpStatusCode").GetInt32());
            Assert.AreEqual("0x8004023b", details.GetProperty("errorCode").GetString());
            Assert.AreEqual("""{"Scope":"Org"}""", details.GetProperty("requestPayload").GetString());
            Assert.AreEqual("accepted", result.StructuredContent!.Value.GetProperty("elicitation").GetProperty("decision").GetString());
        }
    }
}
