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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
[DoNotParallelize]
public sealed class BatchItemsOperationsTests
{
    private int _previousWaitScalePercent;

    [TestInitialize]
    public void Setup()
    {
        _previousWaitScalePercent = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
    }

    [TestCleanup]
    public void Cleanup()
    {
        MetadataOperationWaitHelper.WaitScalePercent = _previousWaitScalePercent;
    }

    // ── manage_schema(column) tests ─────────────────────────────────────────

    [TestMethod]
    public async Task Column_SingleItem_RemainsBackwardCompatibleAndPublishesByDefault()
    {
        using var harness = new ColumnHarness();
        var router = new ManageSchemaTool(CreateResolver(harness.Fake));

        var result = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "account",
            solution_name: "MySol",
            payload: new JsonObject
            {
                ["schema_name"] = "abix_Code",
                ["display_name"] = "Code",
                ["attribute_type"] = "string",
                ["max_length"] = 50
            });

        Assert.IsFalse(result.IsError == true, GetText(result));
        var json = GetStructuredJson(result);
        Assert.AreEqual("created", json["status"]?.GetValue<string>());
        Assert.AreEqual("abix_code", json["logicalName"]?.GetValue<string>());
        Assert.IsTrue(json["published"]?.GetValue<bool>() ?? false);
        Assert.IsNull(json["results"]);
        Assert.AreEqual(1, harness.CreatedAttributes.Count);
        Assert.AreEqual(1, harness.PublishRequests.Count);
    }

    [TestMethod]
    public async Task Column_BatchCreate_DefaultsToNoPublish_AndReturnsCompactSummary()
    {
        using var harness = new ColumnHarness();
        var router = new ManageSchemaTool(CreateResolver(harness.Fake));

        var result = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "account",
            solution_name: "MySol",
            payload: new JsonObject
            {
                ["items"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["schema_name"] = "abix_Code",
                        ["display_name"] = "Code",
                        ["attribute_type"] = "string",
                        ["max_length"] = 50,
                        ["required_level"] = "ApplicationRequired"
                    },
                    new JsonObject
                    {
                        ["entity_name"] = "contact",
                        ["schema_name"] = "abix_Rank",
                        ["display_name"] = "Rank",
                        ["attribute_type"] = "integer",
                        ["is_audit_enabled"] = true
                    }
                }
            });

        Assert.IsFalse(result.IsError == true, GetText(result));
        var json = GetStructuredJson(result);
        Assert.AreEqual("success", json["status"]?.GetValue<string>());
        Assert.AreEqual(2, json["total"]?.GetValue<int>());
        Assert.AreEqual(2, json["succeeded"]?.GetValue<int>());
        Assert.AreEqual(0, json["failed"]?.GetValue<int>());
        Assert.IsFalse(json["published"]?.GetValue<bool>() ?? true);
        Assert.AreEqual(0, harness.PublishRequests.Count);
        Assert.AreEqual(2, harness.CreatedAttributes.Count);

        var items = json["results"]!.AsArray();
        Assert.AreEqual(2, items.Count);
        Assert.AreEqual(0, items[0]!["index"]!.GetValue<int>());
        Assert.AreEqual("abix_code", items[0]!["key"]!.GetValue<string>());
        Assert.AreEqual("account", items[0]!["entity"]!.GetValue<string>());
        Assert.AreEqual("ok", items[0]!["status"]!.GetValue<string>());
        Assert.IsFalse(string.IsNullOrWhiteSpace(items[0]!["id"]?.GetValue<string>()));

        Assert.AreEqual(1, items[1]!["index"]!.GetValue<int>());
        Assert.AreEqual("abix_rank", items[1]!["key"]!.GetValue<string>());
        Assert.AreEqual("contact", items[1]!["entity"]!.GetValue<string>());
        Assert.AreEqual("ok", items[1]!["status"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task Column_BatchCreate_WithPublishTrue_PublishesAffectedTablesOnceAtEnd()
    {
        using var harness = new ColumnHarness();
        var router = new ManageSchemaTool(CreateResolver(harness.Fake));

        var result = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "account",
            solution_name: "MySol",
            payload: new JsonObject
            {
                ["publish"] = true,
                ["items"] = new JsonArray
                {
                    new JsonObject { ["schema_name"] = "abix_One", ["display_name"] = "One", ["attribute_type"] = "string" },
                    new JsonObject { ["schema_name"] = "abix_Two", ["display_name"] = "Two", ["attribute_type"] = "string" },
                    new JsonObject { ["entity_name"] = "contact", ["schema_name"] = "abix_Three", ["display_name"] = "Three", ["attribute_type"] = "integer" }
                }
            });

        Assert.IsFalse(result.IsError == true, GetText(result));
        var json = GetStructuredJson(result);
        Assert.AreEqual("success", json["status"]?.GetValue<string>());
        Assert.AreEqual(3, json["succeeded"]?.GetValue<int>());
        Assert.IsTrue(json["published"]?.GetValue<bool>() ?? false);
        Assert.AreEqual(1, harness.PublishRequests.Count, "Batch with publish=true must publish exactly once at the end.");
        StringAssert.Contains(harness.PublishRequests[0].ParameterXml, "<entity>account</entity>");
        StringAssert.Contains(harness.PublishRequests[0].ParameterXml, "<entity>contact</entity>");
    }

    [TestMethod]
    public async Task Column_BatchUpdate_PartialFailure_RespectsContinueOnError()
    {
        using var harness = new ColumnHarness();
        harness.AddExistingAttribute("account", "abix_first", "First");
        harness.AddExistingAttribute("account", "abix_third", "Third");
        var router = new ManageSchemaTool(CreateResolver(harness.Fake));

        // continue_on_error = true (default)
        var continueResult = await router.InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: "account",
            payload: new JsonObject
            {
                ["continue_on_error"] = true,
                ["items"] = new JsonArray
                {
                    new JsonObject { ["name"] = "abix_first", ["display_name"] = "First Updated" },
                    new JsonObject { ["name"] = "abix_missing", ["display_name"] = "Missing" },
                    new JsonObject { ["name"] = "abix_third", ["display_name"] = "Third Updated" }
                }
            });

        var cJson = GetStructuredJson(continueResult);
        Assert.AreEqual("partial", cJson["status"]?.GetValue<string>());
        Assert.AreEqual(3, cJson["total"]?.GetValue<int>());
        Assert.AreEqual(2, cJson["succeeded"]?.GetValue<int>());
        Assert.AreEqual(1, cJson["failed"]?.GetValue<int>());
        Assert.AreEqual(3, cJson["results"]!.AsArray().Count);
        Assert.AreEqual("ok", cJson["results"]![0]!["status"]!.GetValue<string>());
        Assert.AreEqual("error", cJson["results"]![1]!["status"]!.GetValue<string>());
        Assert.IsFalse(string.IsNullOrWhiteSpace(cJson["results"]![1]!["error"]?.GetValue<string>()));
        Assert.AreEqual("ok", cJson["results"]![2]!["status"]!.GetValue<string>());
        Assert.AreEqual(0, harness.PublishRequests.Count);

        // continue_on_error = false
        harness.UpdatedAttributes.Clear();
        var stopResult = await router.InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: "account",
            payload: new JsonObject
            {
                ["continue_on_error"] = false,
                ["items"] = new JsonArray
                {
                    new JsonObject { ["name"] = "abix_first", ["display_name"] = "First Again" },
                    new JsonObject { ["name"] = "abix_missing", ["display_name"] = "Missing" },
                    new JsonObject { ["name"] = "abix_third", ["display_name"] = "Should Not Run" }
                }
            });

        var sJson = GetStructuredJson(stopResult);
        Assert.AreEqual("partial", sJson["status"]?.GetValue<string>());
        Assert.AreEqual(3, sJson["total"]?.GetValue<int>());
        Assert.AreEqual(1, sJson["succeeded"]?.GetValue<int>());
        Assert.AreEqual(1, sJson["failed"]?.GetValue<int>());
        Assert.AreEqual(1, sJson["skipped"]?.GetValue<int>());
        Assert.AreEqual(2, sJson["results"]!.AsArray().Count);
        Assert.AreEqual(1, harness.UpdatedAttributes.Count);
    }

    [TestMethod]
    public async Task Column_BatchCreate_DryRun_DoesNotWriteOrPublish()
    {
        using var harness = new ColumnHarness();
        var router = new ManageSchemaTool(CreateResolver(harness.Fake, dryRun: true));

        var result = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "account",
            solution_name: "MySol",
            payload: new JsonObject
            {
                ["publish"] = true,
                ["items"] = new JsonArray
                {
                    new JsonObject { ["schema_name"] = "abix_DryOne", ["display_name"] = "Dry One", ["attribute_type"] = "string" },
                    new JsonObject { ["schema_name"] = "abix_DryTwo", ["display_name"] = "Dry Two", ["attribute_type"] = "integer" }
                }
            });

        Assert.IsFalse(result.IsError == true, GetText(result));
        var json = GetStructuredJson(result);
        Assert.AreEqual("not_executed", json["status"]?.GetValue<string>());
        Assert.AreEqual(2, json["total"]?.GetValue<int>());
        Assert.AreEqual(2, json["succeeded"]?.GetValue<int>());
        Assert.AreEqual(0, json["failed"]?.GetValue<int>());
        Assert.IsFalse(json["published"]?.GetValue<bool>() ?? true);
        Assert.AreEqual(0, harness.CreatedAttributes.Count);
        Assert.AreEqual(0, harness.PublishRequests.Count);
    }

    // ── manage_commanding(command hide/show) tests ──────────────────────────

    [TestMethod]
    public async Task Command_SingleHide_RemainsBackwardCompatibleAndPublishesByDefault()
    {
        using var harness = new CommandHarness();
        var cmdId = harness.AddCommand("account", "Custom Cmd", "abix_custom_cmd", hidden: false);
        var router = new ManageCommandingTool(CreateResolver(harness.Fake));

        var result = await router.InvokeAsync(
            resource: "command",
            action: "hide",
            id: cmdId.ToString("D"));

        Assert.IsFalse(result.IsError == true, GetText(result));
        var json = GetStructuredJson(result);
        Assert.AreEqual("success", json["status"]?.GetValue<string>());
        Assert.AreEqual(cmdId.ToString("D"), json["commandId"]?.GetValue<string>());
        Assert.IsNull(json["results"]);
        Assert.AreEqual(1, harness.UpdatedIds.Count);
        Assert.AreEqual(1, harness.PublishRequests.Count);
    }

    [TestMethod]
    public async Task Command_BatchHide_DefaultsToNoPublish_AndSupportsIdAndUniqueName()
    {
        using var harness = new CommandHarness();
        var cmd1 = harness.AddCommand("account", "Cmd One", "abix_cmd_one", hidden: false);
        var cmd2 = harness.AddCommand("contact", "Cmd Two", "abix_cmd_two", hidden: false);
        var router = new ManageCommandingTool(CreateResolver(harness.Fake));

        var result = await router.InvokeAsync(
            resource: "command",
            action: "hide",
            entity_name: "account",
            payload: new JsonObject
            {
                ["items"] = new JsonArray
                {
                    new JsonObject { ["id"] = cmd1.ToString("D") },
                    new JsonObject { ["uniquename"] = "abix_cmd_two", ["entity_name"] = "contact" }
                }
            });

        Assert.IsFalse(result.IsError == true, GetText(result));
        var json = GetStructuredJson(result);
        Assert.AreEqual("success", json["status"]?.GetValue<string>());
        Assert.AreEqual(2, json["total"]?.GetValue<int>());
        Assert.AreEqual(2, json["succeeded"]?.GetValue<int>());
        Assert.AreEqual(0, json["failed"]?.GetValue<int>());
        Assert.IsFalse(json["published"]?.GetValue<bool>() ?? true);
        Assert.AreEqual(2, harness.UpdatedIds.Count);
        Assert.AreEqual(0, harness.PublishRequests.Count);
        Assert.AreEqual(cmd1.ToString("D"), json["results"]![0]!["id"]!.GetValue<string>());
        Assert.AreEqual(cmd2.ToString("D"), json["results"]![1]!["id"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task Command_BatchHideAndShow_WithPublishTrue_PublishesOnceAtEnd()
    {
        using var harness = new CommandHarness();
        var cmd1 = harness.AddCommand("account", "Cmd One", "abix_cmd_one", hidden: false);
        var cmd2 = harness.AddCommand("account", "Cmd Two", "abix_cmd_two", hidden: false);
        var cmd3 = harness.AddCommand("contact", "Cmd Three", "abix_cmd_three", hidden: false);
        var router = new ManageCommandingTool(CreateResolver(harness.Fake));

        var hideResult = await router.InvokeAsync(
            resource: "command",
            action: "hide",
            payload: new JsonObject
            {
                ["publish"] = true,
                ["items"] = new JsonArray
                {
                    new JsonObject { ["id"] = cmd1.ToString("D") },
                    new JsonObject { ["id"] = cmd2.ToString("D") },
                    new JsonObject { ["id"] = cmd3.ToString("D") }
                }
            });

        Assert.IsFalse(hideResult.IsError == true, GetText(hideResult));
        var hideJson = GetStructuredJson(hideResult);
        Assert.AreEqual("success", hideJson["status"]?.GetValue<string>());
        Assert.IsTrue(hideJson["published"]?.GetValue<bool>() ?? false);
        Assert.AreEqual(1, harness.PublishRequests.Count, "Batch hide with publish=true must publish exactly once.");
        StringAssert.Contains(harness.PublishRequests[0].ParameterXml, "<entity>account</entity>");
        StringAssert.Contains(harness.PublishRequests[0].ParameterXml, "<entity>contact</entity>");

        harness.PublishRequests.Clear();
        var showResult = await router.InvokeAsync(
            resource: "command",
            action: "show",
            payload: new JsonObject
            {
                ["publish"] = true,
                ["items"] = new JsonArray
                {
                    new JsonObject { ["id"] = cmd1.ToString("D") },
                    new JsonObject { ["id"] = cmd3.ToString("D") }
                }
            });

        Assert.IsFalse(showResult.IsError == true, GetText(showResult));
        var showJson = GetStructuredJson(showResult);
        Assert.AreEqual("success", showJson["status"]?.GetValue<string>());
        Assert.IsTrue(showJson["published"]?.GetValue<bool>() ?? false);
        Assert.AreEqual(1, harness.PublishRequests.Count, "Batch show with publish=true must publish exactly once.");
    }

    [TestMethod]
    public async Task Command_BatchHide_PartialFailure_RespectsContinueOnError()
    {
        using var harness = new CommandHarness();
        var cmd1 = harness.AddCommand("account", "Cmd One", "abix_cmd_one", hidden: false);
        var cmd2 = harness.AddCommand("account", "Cmd Two", "abix_cmd_two", hidden: false);
        var missingId = Guid.NewGuid();
        var router = new ManageCommandingTool(CreateResolver(harness.Fake));

        // continue_on_error = true
        var contResult = await router.InvokeAsync(
            resource: "command",
            action: "hide",
            payload: new JsonObject
            {
                ["continue_on_error"] = true,
                ["items"] = new JsonArray
                {
                    new JsonObject { ["id"] = cmd1.ToString("D") },
                    new JsonObject { ["id"] = missingId.ToString("D") },
                    new JsonObject { ["id"] = cmd2.ToString("D") }
                }
            });

        var cJson = GetStructuredJson(contResult);
        Assert.AreEqual("partial", cJson["status"]?.GetValue<string>());
        Assert.AreEqual(3, cJson["total"]?.GetValue<int>());
        Assert.AreEqual(2, cJson["succeeded"]?.GetValue<int>());
        Assert.AreEqual(1, cJson["failed"]?.GetValue<int>());
        Assert.AreEqual("error", cJson["results"]![1]!["status"]!.GetValue<string>());
        Assert.AreEqual("ok", cJson["results"]![2]!["status"]!.GetValue<string>());

        // Reset hidden state and test continue_on_error = false
        harness.SetHidden(cmd1, false);
        harness.SetHidden(cmd2, false);
        harness.UpdatedIds.Clear();

        var stopResult = await router.InvokeAsync(
            resource: "command",
            action: "hide",
            payload: new JsonObject
            {
                ["continue_on_error"] = false,
                ["items"] = new JsonArray
                {
                    new JsonObject { ["id"] = cmd1.ToString("D") },
                    new JsonObject { ["id"] = missingId.ToString("D") },
                    new JsonObject { ["id"] = cmd2.ToString("D") }
                }
            });

        var sJson = GetStructuredJson(stopResult);
        Assert.AreEqual("partial", sJson["status"]?.GetValue<string>());
        Assert.AreEqual(3, sJson["total"]?.GetValue<int>());
        Assert.AreEqual(1, sJson["succeeded"]?.GetValue<int>());
        Assert.AreEqual(1, sJson["failed"]?.GetValue<int>());
        Assert.AreEqual(1, sJson["skipped"]?.GetValue<int>());
        Assert.AreEqual(2, sJson["results"]!.AsArray().Count);
        Assert.AreEqual(1, harness.UpdatedIds.Count);
    }

    [TestMethod]
    public async Task Command_BatchHide_DryRun_DoesNotWriteOrPublish()
    {
        using var harness = new CommandHarness();
        var cmd1 = harness.AddCommand("account", "Cmd One", "abix_cmd_one", hidden: false);
        var router = new ManageCommandingTool(CreateResolver(harness.Fake, dryRun: true));

        var result = await router.InvokeAsync(
            resource: "command",
            action: "hide",
            entity_name: "account",
            payload: new JsonObject
            {
                ["publish"] = true,
                ["app_name"] = "Sales Hub",
                ["location"] = "sub_grid",
                ["items"] = new JsonArray
                {
                    new JsonObject { ["id"] = cmd1.ToString("D") },
                    new JsonObject { ["name"] = "Delete" }
                }
            });

        Assert.IsFalse(result.IsError == true, GetText(result));
        var json = GetStructuredJson(result);
        Assert.AreEqual("not_executed", json["status"]?.GetValue<string>());
        Assert.AreEqual(2, json["total"]?.GetValue<int>());
        Assert.AreEqual(2, json["succeeded"]?.GetValue<int>());
        Assert.AreEqual(0, json["failed"]?.GetValue<int>());
        Assert.IsFalse(json["published"]?.GetValue<bool>() ?? true);
        Assert.AreEqual(0, harness.UpdatedIds.Count);
        Assert.AreEqual(0, harness.PublishRequests.Count);
    }

    [TestMethod]
    public void InputSchema_ExposesBatchItemsAndContinueOnError_PreservingFlyoutSchema()
    {
        var services = new ServiceCollection();
        services.AddMcpServer().WithToolsFromAssembly(typeof(McpServerHost).Assembly);
        services.PostConfigure<McpServerOptions>(options =>
            McpServerHost.ConfigureToolCatalog(options, McpServerHost.GetToolCatalog()));
        using var sp = services.BuildServiceProvider();
        var tools = sp.GetRequiredService<IOptions<McpServerOptions>>().Value.ToolCollection!
            .ToDictionary(t => t.ProtocolTool.Name, t => t.ProtocolTool);

        var schemaPayload = JsonNode.Parse(tools["manage_schema"].InputSchema.GetRawText())!["properties"]!["payload"]!["properties"]!.AsObject();
        Assert.IsTrue(schemaPayload.ContainsKey("items"));
        Assert.IsTrue(schemaPayload.ContainsKey("continue_on_error"));
        Assert.AreEqual("array", schemaPayload["items"]!["type"]!.GetValue<string>());

        var cmdPayload = JsonNode.Parse(tools["manage_commanding"].InputSchema.GetRawText())!["properties"]!["payload"]!["properties"]!.AsObject();
        Assert.IsTrue(cmdPayload.ContainsKey("continue_on_error"));
        var cmdItemProps = cmdPayload["items"]!["items"]!["properties"]!.AsObject();
        Assert.IsTrue(cmdItemProps.ContainsKey("sequence"), "Flyout sequence property must be preserved.");
        Assert.IsTrue(cmdItemProps.ContainsKey("id"));
        Assert.IsTrue(cmdItemProps.ContainsKey("entity_name"));
        Assert.IsTrue(cmdItemProps.ContainsKey("uniquename"));
    }

    // ── Test Harnesses ──────────────────────────────────────────────────────

    private sealed class ColumnHarness : IDisposable
    {
        public FakeSdkClient Fake { get; } = new() { MirrorDraftReads = true };
        public List<CreateAttributeRequest> CreatedAttributes { get; } = new();
        public List<UpdateAttributeRequest> UpdatedAttributes { get; } = new();
        public List<PublishXmlRequest> PublishRequests { get; } = new();

        private readonly Dictionary<string, List<AttributeMetadata>> _attributesByEntity = new(StringComparer.OrdinalIgnoreCase)
        {
            ["account"] = [TestMetadata.String("name", "Name")],
            ["contact"] = [TestMetadata.String("fullname", "Full Name")]
        };

        private readonly Guid _publisherId = Guid.NewGuid();

        public ColumnHarness()
        {
            Fake.OnRetrieve = (entityName, id, _) =>
            {
                if (string.Equals(entityName, "publisher", StringComparison.OrdinalIgnoreCase))
                    return new Entity("publisher", id) { ["customizationprefix"] = "abix" };
                return new Entity(entityName, id);
            };

            Fake.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe)
                {
                    if (string.Equals(qe.EntityName, "solution", StringComparison.OrdinalIgnoreCase))
                    {
                        var sol = new Entity("solution", Guid.NewGuid())
                        {
                            ["uniquename"] = "MySol",
                            ["friendlyname"] = "My Solution",
                            ["ismanaged"] = false,
                            ["publisherid"] = new EntityReference("publisher", _publisherId),
                            ["publisher.customizationprefix"] = new AliasedValue("publisher", "customizationprefix", "abix")
                        };
                        return new EntityCollection([sol]);
                    }
                    if (string.Equals(qe.EntityName, "publisher", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([new Entity("publisher", _publisherId) { ["customizationprefix"] = "abix" }]);
                    }
                    if (string.Equals(qe.EntityName, "organization", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);
                    }
                }
                return new EntityCollection();
            };

            Fake.OnExecute = request =>
            {
                switch (request)
                {
                    case RetrieveAllEntitiesRequest:
                        return new RetrieveAllEntitiesResponse
                        {
                            Results = { ["EntityMetadata"] = _attributesByEntity.Keys.Select(BuildEntityMetadata).ToArray() }
                        };
                    case RetrieveEntityRequest req:
                    {
                        var logical = req.LogicalName?.ToLowerInvariant() ?? "";
                        if (!_attributesByEntity.ContainsKey(logical))
                            throw new System.ServiceModel.FaultException($"Entity '{logical}' not found.");
                        return new RetrieveEntityResponse
                        {
                            Results = { ["EntityMetadata"] = BuildEntityMetadata(logical) }
                        };
                    }
                    case RetrieveAttributeRequest req:
                    {
                        var logical = req.EntityLogicalName?.ToLowerInvariant() ?? "";
                        var attr = _attributesByEntity.TryGetValue(logical, out var list)
                            ? list.FirstOrDefault(a => string.Equals(a.LogicalName, req.LogicalName, StringComparison.OrdinalIgnoreCase))
                            : null;
                        if (attr == null)
                            throw new System.ServiceModel.FaultException($"Attribute '{req.LogicalName}' not found on '{logical}'.");
                        return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = attr } };
                    }
                    case CreateAttributeRequest req:
                    {
                        CreatedAttributes.Add(req);
                        var id = Guid.NewGuid();
                        var attr = req.Attribute;
                        attr.MetadataId = id;
                        attr.LogicalName ??= attr.SchemaName?.ToLowerInvariant();
                        _attributesByEntity[req.EntityName].Add(attr);
                        return new CreateAttributeResponse { Results = { ["AttributeId"] = id } };
                    }
                    case UpdateAttributeRequest req:
                    {
                        UpdatedAttributes.Add(req);
                        return new UpdateAttributeResponse();
                    }
                    case PublishXmlRequest pub:
                    {
                        PublishRequests.Add(pub);
                        return new PublishXmlResponse();
                    }
                    default:
                        return new OrganizationResponse();
                }
            };
        }

        public void AddExistingAttribute(string entity, string logicalName, string displayName)
        {
            var attr = TestMetadata.String(logicalName, displayName);
            attr.MetadataId = Guid.NewGuid();
            _attributesByEntity[entity].Add(attr);
        }

        private EntityMetadata BuildEntityMetadata(string logicalName)
        {
            var display = char.ToUpperInvariant(logicalName[0]) + logicalName.Substring(1);
            return TestMetadata.Entity(logicalName, display, _attributesByEntity[logicalName].ToArray());
        }

        public void Dispose() => Fake.Dispose();
    }

    private sealed class CommandHarness : IDisposable
    {
        public FakeSdkClient Fake { get; } = new() { MirrorDraftReads = true };
        public List<Guid> UpdatedIds { get; } = new();
        public List<PublishXmlRequest> PublishRequests { get; } = new();

        private readonly List<Entity> _appActions = new();
        private readonly Entity _appModule = new("appmodule", Guid.NewGuid())
        {
            ["name"] = "Sales Hub",
            ["uniquename"] = "saleshub"
        };

        public CommandHarness()
        {
            Fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression fe && !string.IsNullOrWhiteSpace(fe.Query))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(
                        fe.Query,
                        @"attribute='appactionid'\s+operator='eq'\s+value='([^']+)'",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (match.Success && Guid.TryParse(match.Groups[1].Value, out var fetchId))
                    {
                        var found = _appActions.FirstOrDefault(e => e.Id == fetchId);
                        return found != null ? new EntityCollection([found]) : new EntityCollection();
                    }
                }
                if (query is QueryExpression qe)
                {
                    if (string.Equals(qe.EntityName, "appaction", StringComparison.OrdinalIgnoreCase))
                    {
                        var matches = _appActions.AsEnumerable();
                        foreach (var cond in qe.Criteria.Conditions)
                        {
                            if (cond.AttributeName == "appactionid" && cond.Values.Count > 0 && cond.Values[0] is Guid id)
                                matches = matches.Where(e => e.Id == id);
                            else if (cond.AttributeName == "uniquename" && cond.Values.Count > 0 && cond.Values[0] is string uq)
                                matches = matches.Where(e => string.Equals(e.GetAttributeValue<string>("uniquename"), uq, StringComparison.OrdinalIgnoreCase));
                        }
                        return new EntityCollection(matches.ToList());
                    }
                    if (string.Equals(qe.EntityName, "appmodule", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([_appModule]);
                }
                return new EntityCollection();
            };

            Fake.OnRetrieve = (entityName, id, _) =>
            {
                if (entityName == "appaction")
                {
                    var found = _appActions.FirstOrDefault(e => e.Id == id);
                    if (found == null)
                        throw new System.ServiceModel.FaultException($"appaction '{id}' not found.");
                    return found;
                }
                return new Entity(entityName, id);
            };

            Fake.OnUpdate = entity =>
            {
                UpdatedIds.Add(entity.Id);
                var existing = _appActions.FirstOrDefault(e => e.Id == entity.Id);
                if (existing != null)
                {
                    foreach (var attr in entity.Attributes)
                        existing[attr.Key] = attr.Value;
                }
            };

            Fake.OnExecute = request =>
            {
                if (request is RetrieveEntityRequest req)
                {
                    var logical = req.LogicalName?.ToLowerInvariant() ?? "account";
                    return new RetrieveEntityResponse
                    {
                        Results = { ["EntityMetadata"] = TestMetadata.Entity(logical, logical) }
                    };
                }
                if (request is PublishXmlRequest pub)
                {
                    PublishRequests.Add(pub);
                    return new PublishXmlResponse();
                }
                return new OrganizationResponse();
            };
        }

        public Guid AddCommand(string entityLogical, string label, string uniqueName, bool hidden)
        {
            var id = Guid.NewGuid();
            _appActions.Add(new Entity("appaction", id)
            {
                ["appactionid"] = id,
                ["name"] = label,
                ["uniquename"] = uniqueName,
                ["buttonlabeltext"] = label,
                ["hidden"] = hidden,
                ["context"] = new OptionSetValue(1),
                ["contextvalue"] = entityLogical,
                ["location"] = new OptionSetValue(2),
                ["origin"] = new OptionSetValue(0),
                ["appmoduleid"] = new EntityReference("appmodule", _appModule.Id)
            });
            return id;
        }

        public void SetHidden(Guid id, bool hidden)
        {
            var existing = _appActions.First(e => e.Id == id);
            existing["hidden"] = hidden;
        }

        public void Dispose() => Fake.Dispose();
    }

    private static IMcpConnectionResolver CreateResolver(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        var bundle = new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null);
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
