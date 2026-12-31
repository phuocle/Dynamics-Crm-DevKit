#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Command;

[TestClass]
[DoNotParallelize]
public sealed class ManageCommandDraftAppRegressionTests
{
    private static readonly Guid DraftAppId = new("9b591adf-f804-f211-b017-000d3acdcea1");
    private static readonly Guid PublishedAppId = new("22222222-3333-4444-5555-666666666666");
    private const int ObjectDoesNotExist = unchecked((int)0x80040217);

    private int _previousWaitScalePercent;

    [TestInitialize]
    public void Init()
    {
        _previousWaitScalePercent = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
    }

    [TestCleanup]
    public void Cleanup()
    {
        MetadataOperationWaitHelper.WaitScalePercent = _previousWaitScalePercent;
    }

    private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken = default) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }

    private static FaultException<OrganizationServiceFault> AppModuleNotFoundFault(Guid appId, bool includeEntityNameInDetail = true)
    {
        var fault = new OrganizationServiceFault
        {
            ErrorCode = ObjectDoesNotExist,
            Message = $"Entity 'appmodule' With Id = {appId:D} Does Not Exist"
        };
        if (includeEntityNameInDetail)
            fault.ErrorDetails["ApiExceptionSourceKey"] = "Plugin/Microsoft.Crm.ObjectModel.AppModuleService entityName=appmodule";
        return new FaultException<OrganizationServiceFault>(fault, new FaultReason(fault.Message));
    }

    private static (FakeSdkClient Fake, ManageCommandingTool Tool, List<Entity> Created, List<OrganizationRequest> Executed)
        CreateHarness(bool appIsPublished, bool createAppActionRejectsDraftApp)
    {
        var fake = new FakeSdkClient();
        var created = new List<Entity>();
        var executed = new List<OrganizationRequest>();
        var entityMeta = TestMetadata.Entity("abiz_document", "Document", TestMetadata.String("abiz_name", "Name"));
        var entityRecord = new Entity("entity", Guid.NewGuid()) { ["logicalname"] = "abiz_document" };

        var appId = appIsPublished ? PublishedAppId : DraftAppId;
        var appEntity = new Entity("appmodule", appId)
        {
            ["appmoduleid"] = appId,
            ["name"] = appIsPublished ? "Union Hub Published" : "Union Hub Draft",
            ["uniquename"] = appIsPublished ? "abiz_unionhub_pub" : "abiz_unionhub_draft"
        };

        var oobNewTemplate = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord",
            ["uniquename"] = "Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord",
            ["buttonlabeltext"] = "New",
            ["location"] = new OptionSetValue(1),
            ["context"] = new OptionSetValue(0),
            ["origin"] = new OptionSetValue(0),
            ["sequence"] = 10m,
            ["onclickeventtype"] = new OptionSetValue(2)
        };

        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "appmodule")
            {
                if (appIsPublished && id == PublishedAppId)
                    return appEntity;
                throw AppModuleNotFoundFault(id);
            }
            return new Entity(entityName, id);
        };

        fake.OnRetrieveMultiple = query =>
        {
            if (query is FetchExpression fe)
            {
                var xml = fe.Query;
                if (xml.Contains("name='entity'"))
                    return new EntityCollection([entityRecord]);
                if (xml.Contains("name='appaction'"))
                {
                    // Return OOB template only for global template queries (no contextvalue='abiz_document' filter)
                    if (!xml.Contains("abiz_document"))
                        return new EntityCollection([oobNewTemplate]);
                    return new EntityCollection();
                }
            }
            if (query is QueryExpression qe && qe.EntityName == "appmodule")
            {
                return appIsPublished ? new EntityCollection([appEntity]) : new EntityCollection();
            }
            return new EntityCollection();
        };

        fake.OnCreate = entity =>
        {
            if (entity.LogicalName == "appaction" && !appIsPublished && createAppActionRejectsDraftApp)
            {
                var appRef = entity.GetAttributeValue<EntityReference>("appmoduleid");
                if (appRef != null && appRef.Id == DraftAppId)
                    throw AppModuleNotFoundFault(DraftAppId);
            }
            var id = entity.Id == Guid.Empty ? Guid.NewGuid() : entity.Id;
            entity.Id = id;
            created.Add(entity);
            return id;
        };

        fake.OnExecute = request =>
        {
            executed.Add(request);
            return request switch
            {
                RetrieveUnpublishedRequest req when req.Target?.LogicalName == "appmodule" && req.Target.Id == appId =>
                    new RetrieveUnpublishedResponse { Results = { ["Entity"] = appEntity } },
                RetrieveUnpublishedMultipleRequest { Query: QueryExpression qe } when qe.EntityName == "appmodule" =>
                    new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection([appEntity]) } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                RetrieveEntityRibbonRequest => new RetrieveEntityRibbonResponse { Results = { ["CompressedEntityXml"] = Array.Empty<byte>() } },
                _ => new OrganizationResponse()
            };
        };

        var bundle = new ConnectionBundle(
            "test",
            fake.Client,
            dryRun: false,
            impersonating: null,
            orgService: fake.Client,
            orgServiceAsync: fake.Client,
            connectionInfo: null!,
            webApi: null!,
            metadata: null!);

        var tool = new ManageCommandingTool(new SingleResolver(bundle));
        return (fake, tool, created, executed);
    }

    [TestMethod]
    public async Task Hide_DraftApp_ByLabel_ReturnsAppRequiresPublishWithAppIdAndOriginalDataverseError_WithoutPublishing()
    {
        var (fake, tool, created, executed) = CreateHarness(appIsPublished: false, createAppActionRejectsDraftApp: true);
        using (fake)
        {
            var result = await tool.InvokeAsync(
                resource: "command",
                action: "hide",
                entity_name: "abiz_document",
                payload: new JsonObject
                {
                    ["scope"] = "app",
                    ["app_id"] = DraftAppId.ToString("D"),
                    ["location"] = "main_grid",
                    ["label"] = "New",
                    ["publish"] = false
                });

            Assert.IsTrue(result.IsError == true, result.GetText());
            var text = result.GetText();
            StringAssert.Contains(text, "app_requires_publish");
            StringAssert.Contains(text, DraftAppId.ToString("D"));
            StringAssert.Contains(text, "0x80040217");
            StringAssert.Contains(text, "Does Not Exist");
            Assert.IsFalse(text.Contains("FetchXML is missing", StringComparison.OrdinalIgnoreCase),
                $"Must not misreport draft app fault as FetchXML error: {text}");

            // Structured payload includes errorCode, appId, dataverseErrorCode, dataverseError
            Assert.IsNotNull(result.StructuredContent);
            var json = result.StructuredContent.Value.GetRawText();
            StringAssert.Contains(json, "app_requires_publish");
            StringAssert.Contains(json, DraftAppId.ToString("D"));
            StringAssert.Contains(json, "0x80040217");

            // Draft metadata was read via RetrieveUnpublished*, and NO publish request was ever issued
            Assert.IsTrue(executed.Any(r => r is RetrieveUnpublishedRequest or RetrieveUnpublishedMultipleRequest),
                "Expected draft app resolution via RetrieveUnpublished*.");
            Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest),
                "Must preserve app draft state and never auto-publish.");
            Assert.AreEqual(0, created.Count);
        }
    }

    [TestMethod]
    public async Task Hide_DraftApp_BatchByName_ReportsAppRequiresPublishPerItem_WithoutPublishing()
    {
        var (fake, tool, created, executed) = CreateHarness(appIsPublished: false, createAppActionRejectsDraftApp: true);
        using (fake)
        {
            var result = await tool.InvokeAsync(
                resource: "command",
                action: "hide",
                entity_name: "abiz_document",
                payload: new JsonObject
                {
                    ["publish"] = false,
                    ["items"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["scope"] = "app",
                            ["app_id"] = DraftAppId.ToString("D"),
                            ["location"] = "main_grid",
                            ["name"] = "Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord"
                        }
                    }
                });

            Assert.IsNotNull(result.StructuredContent);
            var root = JsonNode.Parse(result.StructuredContent.Value.GetRawText())!.AsObject();
            Assert.AreEqual(1, root["failed"]?.GetValue<int>());
            var item = root["results"]!.AsArray()[0]!.AsObject();
            Assert.AreEqual("error", item["status"]?.GetValue<string>());
            var itemError = item["error"]?.GetValue<string>() ?? "";
            StringAssert.Contains(itemError, "app_requires_publish");
            StringAssert.Contains(itemError, DraftAppId.ToString("D"));
            StringAssert.Contains(itemError, "0x80040217");
            Assert.IsFalse(itemError.Contains("FetchXML is missing", StringComparison.OrdinalIgnoreCase), itemError);

            Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest),
                "Batch hide on draft app must preserve app draft state.");
            Assert.AreEqual(0, created.Count);
        }
    }

    [TestMethod]
    public async Task Hide_DraftApp_WhenDataverseAllowsDraftAppAction_ResolvesDraftUniqueNameAndSucceedsWithoutPublishing()
    {
        var (fake, tool, created, executed) = CreateHarness(appIsPublished: false, createAppActionRejectsDraftApp: false);
        using (fake)
        {
            var result = await tool.InvokeAsync(
                resource: "command",
                action: "hide",
                entity_name: "abiz_document",
                payload: new JsonObject
                {
                    ["scope"] = "app",
                    ["app_id"] = DraftAppId.ToString("D"),
                    ["location"] = "main_grid",
                    ["label"] = "New",
                    ["publish"] = false
                });

            Assert.IsFalse(result.IsError == true, result.GetText());
            Assert.AreEqual(1, created.Count);
            StringAssert.Contains(created[0].GetAttributeValue<string>("uniquename") ?? "", "abiz_unionhub_draft");
            Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest));
        }
    }

    [TestMethod]
    public async Task Hide_PublishedApp_SingleByLabel_And_BatchByName_BothSucceed()
    {
        // 1. Single hide by label
        {
            var (fake, tool, created, executed) = CreateHarness(appIsPublished: true, createAppActionRejectsDraftApp: true);
            using (fake)
            {
                var result = await tool.InvokeAsync(
                    resource: "command",
                    action: "hide",
                    entity_name: "abiz_document",
                    payload: new JsonObject
                    {
                        ["scope"] = "app",
                        ["app_id"] = PublishedAppId.ToString("D"),
                        ["location"] = "main_grid",
                        ["label"] = "New",
                        ["publish"] = false
                    });

                Assert.IsFalse(result.IsError == true, result.GetText());
                Assert.AreEqual(1, created.Count);
                Assert.AreEqual(PublishedAppId, created[0].GetAttributeValue<EntityReference>("appmoduleid")?.Id);
                Assert.AreEqual(true, created[0].GetAttributeValue<bool>("hidden"));
                Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest));
            }
        }

        // 2. Batch hide by canonical OOB name
        {
            var (fake, tool, created, executed) = CreateHarness(appIsPublished: true, createAppActionRejectsDraftApp: true);
            using (fake)
            {
                var result = await tool.InvokeAsync(
                    resource: "command",
                    action: "hide",
                    entity_name: "abiz_document",
                    payload: new JsonObject
                    {
                        ["publish"] = false,
                        ["items"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["scope"] = "app",
                                ["app_id"] = PublishedAppId.ToString("D"),
                                ["location"] = "main_grid",
                                ["name"] = "Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord"
                            }
                        }
                    });

                Assert.IsFalse(result.IsError == true, result.GetText());
                Assert.AreEqual(1, created.Count);
                Assert.AreEqual("Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord", created[0].GetAttributeValue<string>("name"));
                Assert.AreEqual(PublishedAppId, created[0].GetAttributeValue<EntityReference>("appmoduleid")?.Id);
                Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest));
            }
        }
    }

    [TestMethod]
    public void ThrowExceptionFriendly_RealEmptyFetchXml_PreservesFetchXmlDiagnostic_While0x80040217IsNotMisclassified()
    {
        // Real bare "entityName" Dataverse fault from empty <fetch></fetch>
        var fetchFault = new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040203), Message = "entityName" },
            new FaultReason("entityName"));
        var fetchResult = McpToolResults.ThrowExceptionFriendly(fetchFault);
        Assert.IsTrue(fetchResult.IsError == true);
        StringAssert.Contains(fetchResult.GetText(), "FetchXML is missing the required <entity name=\"...\"> element.");

        // Unrelated 0x80040217 fault even when details mention entityName
        var notFoundResult = McpToolResults.ThrowExceptionFriendly(AppModuleNotFoundFault(DraftAppId, includeEntityNameInDetail: true));
        Assert.IsTrue(notFoundResult.IsError == true);
        var notFoundText = notFoundResult.GetText();
        Assert.IsFalse(notFoundText.Contains("FetchXML is missing", StringComparison.OrdinalIgnoreCase), notFoundText);
        StringAssert.Contains(notFoundText, "Does Not Exist");
    }
}
