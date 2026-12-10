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
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Mcp015RegressionTests
{
    [TestCleanup]
    public void Cleanup()
    {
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
}
