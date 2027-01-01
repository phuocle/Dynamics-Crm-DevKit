#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class DeferredPublishOptionTests
{
    [TestMethod]
    [DataRow("denied")]
    [DataRow("service")]
    [DataRow("invalid")]
    [DataRow("canceled")]
    public async Task FailedDraftRead_NeverFallsBackToPublishedOrWrites(string cause)
    {
        using var fake = new FakeSdkClient();
        var id = Guid.NewGuid();
        int fallback = 0, writes = 0, reads = 0;
        fake.OnRetrieveMultiple = _ => { fallback++; return new EntityCollection([new Entity("webresource", id) { ["name"] = "old" }]); };
        fake.OnUpdate = _ => writes++;
        fake.OnExecute = request =>
        {
            if (request is not RetrieveUnpublishedMultipleRequest) { writes++; throw new InvalidOperationException(request.RequestName); }
            reads++;
            return cause switch
            {
                "denied" => throw new UnauthorizedAccessException("denied"),
                "service" => throw new System.ServiceModel.FaultException("draft unavailable"),
                "canceled" => throw new OperationCanceledException(),
                _ => new OrganizationResponse()
            };
        };
        try
        {
            var result = await new ManageAssetsTool(CreateResolver(fake)).InvokeAsync(resource: "webresource",
                action: "update", id: id.ToString(), payload: new JsonObject { ["description"] = "new", ["publish"] = false });
            Assert.IsTrue(result.IsError == true, GetText(result));
        }
        catch (OperationCanceledException) when (cause == "canceled") { }
        Assert.AreEqual(1, reads);
        Assert.AreEqual(0, fallback);
        Assert.AreEqual(0, writes);
        Assert.IsFalse(PublishHelper.IsPublishSuppressed);
    }

    [TestMethod]
    public async Task WebResource_DraftIsVisibleToNextReadAndFinalPublish()
    {
        using var fake = new FakeSdkClient();
        var id = Guid.NewGuid();
        var draft = new Entity("webresource", id) { ["name"] = "ab_/test.js", ["displayname"] = "old", ["webresourcetype"] = new OptionSetValue(3) };
        int reads = 0, publishes = 0;
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnUpdate = row =>
        {
            foreach (var field in row.Attributes) draft[field.Key] = field.Value;
        };
        fake.OnExecute = request =>
        {
            if (request is RetrieveUnpublishedMultipleRequest { Query: QueryExpression { EntityName: "webresource" } })
            {
                reads++;
                return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection([draft]) } };
            }
            if (request is PublishXmlRequest) { publishes++; return new PublishXmlResponse(); }
            throw new InvalidOperationException(request.RequestName);
        };
        var router = new ManageAssetsTool(CreateResolver(fake));
        var changed = await router.InvokeAsync(resource: "webresource", action: "update", id: id.ToString(),
            payload: new JsonObject { ["display_name"] = "first", ["publish"] = false });
        Assert.IsFalse(changed.IsError == true, GetText(changed));
        var read = await router.InvokeAsync(resource: "webresource", action: "detail", id: id.ToString());
        Assert.AreEqual("first", GetStructuredJson(read)["webResources"]?[0]?["displayName"]?.GetValue<string>());
        Assert.AreEqual(0, publishes);
        var final = await router.InvokeAsync(resource: "webresource", action: "update", id: id.ToString(),
            payload: new JsonObject { ["description"] = "second" });
        Assert.IsFalse(final.IsError == true, GetText(final));
        Assert.AreEqual("first", draft["displayname"]);
        Assert.AreEqual("second", draft["description"]);
        Assert.AreEqual(1, publishes);
        Assert.AreEqual(3, reads);
    }

    [TestMethod]
    public void PublishHelper_SuppressPublish_SkipsAllPublishCallsAndRestoresOnDispose()
    {
        var orgService = A.Fake<IOrganizationService>();
        var context = new McpExecutionContext(mutationsBlocked: false);

        Assert.IsFalse(PublishHelper.IsPublishSuppressed);
        using (PublishHelper.SuppressPublish())
        {
            Assert.IsTrue(PublishHelper.IsPublishSuppressed);
            Assert.IsFalse(PublishHelper.PublishEntity(context, orgService, "account"));
            Assert.IsFalse(PublishHelper.PublishEntityRibbon(context, orgService, "account"));
            Assert.IsFalse(PublishHelper.PublishOptionSet(context, orgService, "ab_status"));
            Assert.IsFalse(PublishHelper.PublishWebResource(context, orgService, Guid.NewGuid()));
            Assert.IsFalse(PublishHelper.PublishAppModule(context, orgService, Guid.NewGuid()));
            Assert.IsFalse(PublishHelper.PublishRibbon(context, orgService));
            Assert.IsFalse(PublishHelper.PublishDashboard(context, orgService, Guid.NewGuid()));
            Assert.IsFalse(PublishHelper.PublishSiteMap(context, orgService));
            Assert.IsFalse(PublishHelper.PublishTargeted(context, orgService, new PublishTargetedPayload { EntityNames = ["account"] }));
            Assert.IsFalse(PublishHelper.PublishAllXml(context, orgService));
            Assert.AreEqual(Guid.Empty, PublishHelper.PublishAllAsync(context, orgService));
        }

        Assert.IsFalse(PublishHelper.IsPublishSuppressed);
        A.CallTo(() => orgService.Execute(A<OrganizationRequest>._)).MustNotHaveHappened();
    }

    [TestMethod]
    public async Task ManageSchemaTable_UpdateWithPublishFalse_SkipsPublishXml()
    {
        using var fake = new FakeSdkClient();
        var publishCalls = 0;
        var existingEntity = new EntityMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "ab_invoice",
            SchemaName = "ab_Invoice",
            DisplayName = new Label("Invoice", 1033),
            DisplayCollectionName = new Label("Invoices", 1033),
            OwnershipType = OwnershipTypes.UserOwned,
            IsQuickCreateEnabled = false
        };

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { existingEntity } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = existingEntity } },
            UpdateEntityRequest => new UpdateEntityResponse(),
            PublishXmlRequest => CountPublish(ref publishCalls),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var tool = new ManageSchemaTool(CreateResolver(fake));

        var noPublishResult = await tool.InvokeAsync(
            resource: "table",
            action: "update",
            name: "ab_invoice",
            payload: new JsonObject { ["is_quick_create_enabled"] = true, ["publish"] = false });

        Assert.IsFalse(noPublishResult.IsError == true, GetText(noPublishResult));
        Assert.AreEqual(0, publishCalls, "publish=false must skip PublishXmlRequest.");
        Assert.AreEqual(false, GetStructuredJson(noPublishResult)["published"]?.GetValue<bool>());

        var defaultPublishResult = await tool.InvokeAsync(
            resource: "table",
            action: "update",
            name: "ab_invoice",
            payload: new JsonObject { ["is_quick_create_enabled"] = true });

        Assert.IsFalse(defaultPublishResult.IsError == true, GetText(defaultPublishResult));
        Assert.AreEqual(1, publishCalls, "Default (publish omitted) must preserve publish=true behavior.");
        Assert.AreEqual(true, GetStructuredJson(defaultPublishResult)["published"]?.GetValue<bool>());
    }

    [TestMethod]
    public async Task ManageCommanding_CommandHideWithPublishFalse_SkipsPublishXml()
    {
        using var fake = new FakeSdkClient();
        var publishCalls = 0;
        var cmdId = Guid.NewGuid();

        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("appaction", cmdId)
            {
                ["name"] = "Mscrm.Form.account.Deactivate",
                ["buttonlabeltext"] = "Deactivate",
                ["contextvalue"] = "account",
                ["hidden"] = false,
                ["origin"] = new OptionSetValue(1)
            }
        });
        fake.OnUpdate = _ => { };
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest read => TestMetadata.PublishedTable(read),
            PublishXmlRequest => CountPublish(ref publishCalls),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var tool = new ManageCommandingTool(CreateResolver(fake));

        var skipped = await tool.InvokeAsync(
            resource: "command",
            action: "hide",
            id: cmdId.ToString(),
            payload: new JsonObject { ["publish"] = false });

        Assert.IsFalse(skipped.IsError == true, GetText(skipped));
        Assert.AreEqual(0, publishCalls, "publish=false must skip entity publish on command hide.");
        StringAssert.Contains(GetText(skipped), "Publish skipped (publish=false).");

        var published = await tool.InvokeAsync(
            resource: "command",
            action: "hide",
            id: cmdId.ToString(),
            payload: new JsonObject());

        Assert.IsFalse(published.IsError == true, GetText(published));
        Assert.AreEqual(1, publishCalls, "Default (publish omitted) must publish entity on command hide.");
        StringAssert.Contains(GetText(published), "Entity published.");
    }

    [TestMethod]
    public async Task ManageAssets_WebResourceUpdateWithPublishFalse_SkipsPublishAndReportsPublishedFalse()
    {
        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        var publishCalls = 0;
        var wrId = Guid.NewGuid();

        var wrEntity = new Entity("webresource", wrId)
        {
            ["name"] = "ab_/js/account.js",
            ["displayname"] = "Account JS",
            ["webresourcetype"] = new OptionSetValue(3),
            ["ismanaged"] = false
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { wrEntity });
        fake.OnRetrieve = (_, _, _) => wrEntity;
        fake.OnUpdate = _ => { };
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest read => TestMetadata.PublishedTable(read),
            PublishXmlRequest => CountPublish(ref publishCalls),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var tool = new ManageAssetsTool(CreateResolver(fake));
        var result = await tool.InvokeAsync(
            resource: "webresource",
            action: "update",
            id: wrId.ToString(),
            payload: new JsonObject { ["description"] = "Updated desc", ["publish"] = false });

        Assert.IsFalse(result.IsError == true, GetText(result));
        Assert.AreEqual(0, publishCalls);
        Assert.IsFalse(GetStructuredJson(result)["published"]?.GetValue<bool>() ?? false);
        StringAssert.Contains(GetText(result), "publish skipped (publish=false).");
    }

    [TestMethod]
    public async Task ManageSchema_InvalidPublishType_ReturnsClearError()
    {
        using var fake = new FakeSdkClient();
        var tool = new ManageSchemaTool(CreateResolver(fake));

        var result = await tool.InvokeAsync(
            resource: "table",
            action: "update",
            name: "account",
            payload: new JsonObject { ["publish"] = "not-a-bool" });

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(GetText(result), "publish");
    }

    [TestMethod]
    public void InputSchema_AllPublishCapableToolsExposePublishDefaultTrue()
    {
        var services = new ServiceCollection();
        services.AddMcpServer().WithToolsFromAssembly(typeof(McpServerHost).Assembly);
        services.PostConfigure<McpServerOptions>(options =>
            McpServerHost.ConfigureToolCatalog(options, McpServerHost.GetToolCatalog()));
        using var sp = services.BuildServiceProvider();
        var tools = sp.GetRequiredService<IOptions<McpServerOptions>>().Value.ToolCollection!
            .ToDictionary(t => t.ProtocolTool.Name, t => t.ProtocolTool);

        foreach (var toolName in new[] { "manage_schema", "manage_ui", "manage_commanding", "manage_assets", "manage_admin" })
        {
            var schema = JsonNode.Parse(tools[toolName].InputSchema.GetRawText())!.AsObject();
            var payloadProps = schema["properties"]!["payload"]!["properties"]!.AsObject();
            var publishProp = payloadProps["publish"]?.AsObject();
            Assert.IsNotNull(publishProp, $"{toolName} must expose payload.publish.");
            Assert.AreEqual("boolean", publishProp["type"]?.GetValue<string>(), $"{toolName} payload.publish must be boolean.");
            var description = publishProp["description"]!.GetValue<string>();
            StringAssert.Contains(description, toolName switch
            {
                "manage_ui" => "apply_modern/reset_modern",
                "manage_commanding" => "rebuild_cache",
                "manage_assets" => "webresources",
                "manage_admin" => "PublishAll",
                _ => "tables/choices"
            });
            Assert.AreEqual(true, publishProp["default"]?.GetValue<bool>(), $"{toolName} payload.publish default must be true.");
        }
    }

    private static PublishXmlResponse CountPublish(ref int publishCalls)
    {
        publishCalls++;
        return new PublishXmlResponse();
    }

    private static IMcpConnectionResolver CreateResolver(FakeSdkClient fake)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, connInfo, null, null);
        var resolver = A.Fake<IMcpConnectionResolver>();
        A.CallTo(() => resolver.StartupEnvId).Returns("default");
        A.CallTo(() => resolver.ResolveAsync(A<string?>._, A<CancellationToken>._)).Returns(Task.FromResult(bundle));
        return resolver;
    }

    private static string GetText(CallToolResult result) =>
        result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    private static JsonObject GetStructuredJson(CallToolResult result)
    {
        Assert.IsNotNull(result.StructuredContent, "Expected StructuredContent.");
        return JsonNode.Parse(result.StructuredContent.Value.GetRawText())!.AsObject();
    }
}
