#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn;

[TestClass]
public sealed class StatusTransitionsTests
{
    private const string InvoiceEntity = "ab_invoice";

    // ──────────────────────────────────────────────
    // StatusTransitionHelper XML builder & parser
    // ──────────────────────────────────────────────

    [TestMethod]
    public void BuildTransitionDataXml_ProducesValidDataverseXml()
    {
        var xml = StatusTransitionHelper.BuildTransitionDataXml(1, [288720001, 2]);

        Assert.AreEqual(
            "<allowedtransitions xmlns=\"http://schemas.microsoft.com/crm/2009/WebServices\">" +
            "<allowedtransition sourcestatusid=\"1\" tostatusid=\"288720001\" />" +
            "<allowedtransition sourcestatusid=\"1\" tostatusid=\"2\" />" +
            "</allowedtransitions>",
            xml);
    }

    [TestMethod]
    public void BuildTransitionDataXml_EmptyArray_ProducesEmptyAllowedTransitionsElement()
    {
        var xml = StatusTransitionHelper.BuildTransitionDataXml(2, Array.Empty<int>());

        Assert.AreEqual(
            "<allowedtransitions xmlns=\"http://schemas.microsoft.com/crm/2009/WebServices\" />",
            xml);

        var parsed = StatusTransitionHelper.ParseAllowedTransitions(xml);
        Assert.IsNotNull(parsed);
        Assert.AreEqual(0, parsed.Count);
    }

    [TestMethod]
    public void BuildTransitionDataXml_DeduplicatesTargetIdsPreservingOrder()
    {
        var xml = StatusTransitionHelper.BuildTransitionDataXml(1, [288720001, 2, 288720001]);
        var parsed = StatusTransitionHelper.ParseAllowedTransitions(xml);

        CollectionAssert.AreEqual(new[] { 288720001, 2 }, parsed);
    }

    [TestMethod]
    public void ParseAllowedTransitions_NullEmptyAndMalformed_ReturnsNull()
    {
        Assert.IsNull(StatusTransitionHelper.ParseAllowedTransitions(null));
        Assert.IsNull(StatusTransitionHelper.ParseAllowedTransitions(""));
        Assert.IsNull(StatusTransitionHelper.ParseAllowedTransitions("   "));
        Assert.IsNull(StatusTransitionHelper.ParseAllowedTransitions("<notvalid"));
        Assert.IsNull(StatusTransitionHelper.ParseAllowedTransitions("<other />"));
    }

    // ──────────────────────────────────────────────
    // manage_schema(resource='table') enforce_state_transitions
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task ManageSchemaTable_CreateWithEnforceStateTransitions_SetsEntityMetadataFlag()
    {
        using var fake = new FakeSdkClient();
        CreateEntityRequest? capturedCreate = null;
        var solutionId = Guid.NewGuid();
        var publisherId = Guid.NewGuid();

        fake.OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "organization"
            ? new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } })
            : new EntityCollection(new List<Entity>
            {
                new("solution", solutionId)
                {
                    ["friendlyname"] = "DevKit Solution",
                    ["uniquename"] = "DevKitSolution",
                    ["ismanaged"] = false,
                    ["publisherid"] = new EntityReference("publisher", publisherId)
                }
            });
        fake.OnRetrieve = (entityName, id, _) => new Entity("publisher", id)
        {
            ["customizationprefix"] = "ab",
            ["customizationoptionvalueprefix"] = 28872
        };
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = Array.Empty<EntityMetadata>() } },
            CreateEntityRequest c => Capture(c, () =>
            {
                capturedCreate = c;
                return new CreateEntityResponse { Results = { ["EntityId"] = Guid.NewGuid() } };
            }),
            RetrieveEntityRequest r => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = r.LogicalName, EntitySetName = "ab_invoices" } }
            },
            RetrieveAttributeRequest => new RetrieveAttributeResponse
            {
                Results = { ["AttributeMetadata"] = new StringAttributeMetadata { LogicalName = "ab_name", SchemaName = "ab_Name", MaxLength = 100 } }
            },
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            ["display_name"] = "Invoice",
            ["display_collection_name"] = "Invoices",
            ["enforce_state_transitions"] = true
        };

        var result = await schemaTool.InvokeAsync(
            resource: "table",
            action: "create",
            solution_name: "DevKitSolution",
            payload: payload);

        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        Assert.IsNotNull(capturedCreate);
        Assert.AreEqual(true, capturedCreate.Entity.EnforceStateTransitions);
    }

    [TestMethod]
    public async Task ManageSchemaTable_UpdateEnforceStateTransitions_UpdatesAndPublishes()
    {
        using var fake = new FakeSdkClient();
        UpdateEntityRequest? capturedUpdate = null;
        PublishXmlRequest? capturedPublish = null;
        var retrieveEntityCallsAfterPublish = 0;

        var existingEntity = new EntityMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = InvoiceEntity,
            SchemaName = "ab_Invoice",
            DisplayName = new Label("Invoice", 1033),
            DisplayCollectionName = new Label("Invoices", 1033),
            OwnershipType = OwnershipTypes.UserOwned
        };
        StatusTransitionHelper.SetEnforceStateTransitions(existingEntity, false);

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { existingEntity } } },
            RetrieveEntityRequest => Capture(req, () =>
            {
                if (capturedPublish != null)
                    retrieveEntityCallsAfterPublish++;
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = existingEntity } };
            }),
            UpdateEntityRequest u => Capture(u, () =>
            {
                capturedUpdate = u;
                if (u.Entity.EnforceStateTransitions.HasValue)
                    StatusTransitionHelper.SetEnforceStateTransitions(existingEntity, u.Entity.EnforceStateTransitions.Value);
                return new UpdateEntityResponse();
            }),
            PublishXmlRequest p => Capture(p, () =>
            {
                capturedPublish = p;
                return new PublishXmlResponse();
            }),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));

        var result = await schemaTool.InvokeAsync(
            resource: "table",
            action: "update",
            name: InvoiceEntity,
            payload: new JsonObject { ["enforce_state_transitions"] = true });

        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        Assert.IsNotNull(capturedUpdate);
        Assert.AreEqual(true, capturedUpdate.Entity.EnforceStateTransitions);
        Assert.IsTrue(capturedUpdate.MergeLabels);
        Assert.IsNotNull(capturedPublish);
        Assert.AreEqual(1, retrieveEntityCallsAfterPublish, "Should re-read EntityMetadata after PublishXml to verify persistence.");

        // Verify DataContractSerializer actually serializes EnforceStateTransitions on UpdateEntityRequest.Entity
        var serializer = new System.Runtime.Serialization.DataContractSerializer(typeof(EntityMetadata));
        using var ms = new System.IO.MemoryStream();
        serializer.WriteObject(ms, capturedUpdate.Entity);
        var serializedXml = System.Text.Encoding.UTF8.GetString(ms.ToArray());
        StringAssert.Contains(serializedXml, "<EnforceStateTransitions>true</EnforceStateTransitions>");

        var structured = GetStructuredJson(result);
        Assert.AreEqual("updated", structured["status"]?.GetValue<string>());
        Assert.AreEqual(true, structured["enforceStateTransitions"]?.GetValue<bool>());
        Assert.AreEqual("false", structured["changes"]?["enforceStateTransitions"]?["oldValue"]?.GetValue<string>());
        Assert.AreEqual("true", structured["changes"]?["enforceStateTransitions"]?["newValue"]?.GetValue<string>());
    }

    [TestMethod]
    public async Task ManageSchemaTable_UpdateEnforceStateTransitions_FailsClearlyWhenDataverseDoesNotPersist()
    {
        using var fake = new FakeSdkClient();
        UpdateEntityRequest? capturedUpdate = null;
        PublishXmlRequest? capturedPublish = null;

        var existingEntity = new EntityMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = InvoiceEntity,
            SchemaName = "ab_Invoice",
            DisplayName = new Label("Invoice", 1033),
            DisplayCollectionName = new Label("Invoices", 1033),
            OwnershipType = OwnershipTypes.UserOwned
        };
        StatusTransitionHelper.SetEnforceStateTransitions(existingEntity, false);

        // Simulate live Dataverse ignoring EnforceStateTransitions on UpdateEntityRequest
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { existingEntity } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = existingEntity } },
            UpdateEntityRequest u => Capture(u, () =>
            {
                capturedUpdate = u;
                return new UpdateEntityResponse();
            }),
            PublishXmlRequest p => Capture(p, () =>
            {
                capturedPublish = p;
                return new PublishXmlResponse();
            }),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));

        var result = await schemaTool.InvokeAsync(
            resource: "table",
            action: "update",
            name: InvoiceEntity,
            payload: new JsonObject { ["enforce_state_transitions"] = true });

        Assert.IsNotNull(capturedUpdate);
        Assert.AreEqual(true, capturedUpdate.Entity.EnforceStateTransitions);
        Assert.IsNotNull(capturedPublish);
        Assert.IsTrue(result.IsError == true, "Must fail clearly when Dataverse does not persist EnforceStateTransitions.");
        var text = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";
        StringAssert.Contains(text, "did not persist");
        StringAssert.Contains(text, "requested true");
        StringAssert.Contains(text, "false");
        StringAssert.Contains(text, "Classic Solution Explorer");
    }

    // ──────────────────────────────────────────────
    // manage_schema(resource='column') statuscode allowed_transitions
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task ManageSchemaColumn_StatusCode_UpdateOptionsWithAllowedTransitionsOnly_UpdatesTransitionDataAndPublishes()
    {
        using var fake = new FakeSdkClient();
        var statusAttr = BuildInvoiceStatusAttribute();
        var entityMeta = BuildInvoiceEntity(statusAttr, enforceTransitions: true);
        var updateOptionCalls = 0;
        UpdateAttributeRequest? capturedAttrUpdate = null;
        PublishXmlRequest? capturedPublish = null;

        SetupStatusColumnFake(fake, entityMeta, statusAttr,
            onUpdateOption: _ => updateOptionCalls++,
            onUpdateAttr: u => capturedAttrUpdate = u,
            onPublish: p => capturedPublish = p);

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            ["update_options"] = new JsonArray
            {
                new JsonObject { ["value"] = 1, ["allowed_transitions"] = new JsonArray(288720001) },
                new JsonObject { ["value"] = 288720001, ["allowed_transitions"] = new JsonArray(2) },
                new JsonObject { ["value"] = 2, ["allowed_transitions"] = new JsonArray() }
            }
        };

        var result = await schemaTool.InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: InvoiceEntity,
            name: "statuscode",
            payload: payload);

        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        Assert.AreEqual(0, updateOptionCalls, "Transition-only updates should not send unnecessary UpdateOptionValueRequest.");
        Assert.IsNotNull(capturedAttrUpdate, "Expected UpdateAttributeRequest with TransitionData.");
        Assert.IsNotNull(capturedPublish, "Expected table publish after transition update.");

        var updatedStatus = (StatusAttributeMetadata)capturedAttrUpdate.Attribute;
        var draft = updatedStatus.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 1);
        var ready = updatedStatus.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 288720001);
        var posted = updatedStatus.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 2);

        CollectionAssert.AreEqual(new[] { 288720001 }, StatusTransitionHelper.ParseAllowedTransitions(draft.TransitionData));
        CollectionAssert.AreEqual(new[] { 2 }, StatusTransitionHelper.ParseAllowedTransitions(ready.TransitionData));
        CollectionAssert.AreEqual(Array.Empty<int>(), StatusTransitionHelper.ParseAllowedTransitions(posted.TransitionData));
    }

    [TestMethod]
    public async Task ManageSchemaColumn_StatusCode_AddOptionsWithAllowedTransitions_InsertsAndSetsTransitionData()
    {
        using var fake = new FakeSdkClient();
        var statusAttr = BuildInvoiceStatusAttribute();
        var entityMeta = BuildInvoiceEntity(statusAttr, enforceTransitions: true);
        InsertStatusValueRequest? capturedInsert = null;
        UpdateAttributeRequest? capturedAttrUpdate = null;

        SetupStatusColumnFake(fake, entityMeta, statusAttr,
            onInsertStatus: ins =>
            {
                capturedInsert = ins;
                var val = ins.Value ?? 288720002;
                statusAttr.OptionSet.Options.Add(new StatusOptionMetadata
                {
                    Value = val,
                    State = ins.StateCode,
                    Label = ins.Label
                });
                return val;
            },
            onUpdateAttr: u => capturedAttrUpdate = u);

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            ["add_options"] = new JsonArray
            {
                new JsonObject
                {
                    ["label"] = "Approved",
                    ["value"] = 288720002,
                    ["state"] = 0,
                    ["allowed_transitions"] = new JsonArray(2)
                }
            }
        };

        var result = await schemaTool.InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: InvoiceEntity,
            name: "statuscode",
            payload: payload);

        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        Assert.IsNotNull(capturedInsert);
        Assert.IsNotNull(capturedAttrUpdate);

        var updatedStatus = (StatusAttributeMetadata)capturedAttrUpdate.Attribute;
        var approved = updatedStatus.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 288720002);
        CollectionAssert.AreEqual(new[] { 2 }, StatusTransitionHelper.ParseAllowedTransitions(approved.TransitionData));
    }

    [TestMethod]
    public async Task ManageSchemaColumn_StatusCode_OptionsPayload_UpdatesExistingAndInsertsNewWithTransitions()
    {
        using var fake = new FakeSdkClient();
        var statusAttr = BuildInvoiceStatusAttribute();
        var entityMeta = BuildInvoiceEntity(statusAttr, enforceTransitions: true);
        var insertedValues = new List<int>();
        UpdateAttributeRequest? capturedAttrUpdate = null;

        SetupStatusColumnFake(fake, entityMeta, statusAttr,
            onInsertStatus: ins =>
            {
                var val = ins.Value ?? 288720003;
                insertedValues.Add(val);
                statusAttr.OptionSet.Options.Add(new StatusOptionMetadata
                {
                    Value = val,
                    State = ins.StateCode,
                    Label = ins.Label
                });
                return val;
            },
            onUpdateAttr: u => capturedAttrUpdate = u);

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            ["options"] = new JsonArray
            {
                new JsonObject { ["value"] = 1, ["allowed_transitions"] = new JsonArray(288720003) },
                new JsonObject { ["label"] = "Reviewed", ["value"] = 288720003, ["state"] = 0, ["allowed_transitions"] = new JsonArray(2) }
            }
        };

        var result = await schemaTool.InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: InvoiceEntity,
            name: "statuscode",
            payload: payload);

        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        CollectionAssert.AreEqual(new[] { 288720003 }, insertedValues);
        Assert.IsNotNull(capturedAttrUpdate);

        var updatedStatus = (StatusAttributeMetadata)capturedAttrUpdate.Attribute;
        var draft = updatedStatus.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 1);
        var reviewed = updatedStatus.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 288720003);
        CollectionAssert.AreEqual(new[] { 288720003 }, StatusTransitionHelper.ParseAllowedTransitions(draft.TransitionData));
        CollectionAssert.AreEqual(new[] { 2 }, StatusTransitionHelper.ParseAllowedTransitions(reviewed.TransitionData));
    }

    [TestMethod]
    public async Task ManageSchemaColumn_NonStatusPicklist_RejectsAllowedTransitions()
    {
        using var fake = new FakeSdkClient();
        var picklistAttr = new PicklistAttributeMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "ab_priority",
            SchemaName = "ab_Priority",
            DisplayName = new Label("Priority", 1033),
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new OptionMetadata(new Label("Low", 1033), 100000000)
            })
        };
        var entityMeta = BuildInvoiceEntity(picklistAttr, enforceTransitions: false);

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            RetrieveAttributeRequest => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = picklistAttr } },
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            ["update_options"] = new JsonArray
            {
                new JsonObject { ["value"] = 100000000, ["allowed_transitions"] = new JsonArray(100000001) }
            }
        };

        var result = await schemaTool.InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: InvoiceEntity,
            name: "ab_priority",
            payload: payload);

        Assert.IsTrue(result.IsError);
        var text = result.Content.OfType<TextContentBlock>().First().Text;
        StringAssert.Contains(text, "allowed_transitions");
        StringAssert.Contains(text, "statuscode");
    }

    // ──────────────────────────────────────────────
    // inspect_metadata(resource='tables') exposes enforceStateTransitions & allowedTransitions
    // ──────────────────────────────────────────────

    [TestMethod]
    [DataRow("standard")]
    [DataRow("full")]
    public async Task InspectMetadataTables_ExposesEnforceStateTransitionsAndAllowedTransitions(string detailLevel)
    {
        using var fake = new FakeSdkClient();
        var statusAttr = BuildInvoiceStatusAttribute();
        ((StatusOptionMetadata)statusAttr.OptionSet.Options[0]).TransitionData =
            StatusTransitionHelper.BuildTransitionDataXml(1, [288720001]);
        ((StatusOptionMetadata)statusAttr.OptionSet.Options[1]).TransitionData =
            StatusTransitionHelper.BuildTransitionDataXml(288720001, [2]);
        ((StatusOptionMetadata)statusAttr.OptionSet.Options[2]).TransitionData =
            StatusTransitionHelper.BuildTransitionDataXml(2, Array.Empty<int>());

        var entityMeta = BuildInvoiceEntity(statusAttr, enforceTransitions: true);
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var tool = new GetTablesTool(new MetadataService(fake.Client));
        var result = await tool.get_tables(entity_name: InvoiceEntity, filter: "statuscode", detail_level: detailLevel);

        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        var structured = GetStructuredJson(result);
        var table = structured["table"]?.AsObject();
        Assert.IsNotNull(table);
        Assert.AreEqual(true, table["enforceStateTransitions"]?.GetValue<bool>());

        var statusCodeAttr = table["attributes"]?.AsArray().FirstOrDefault(a => a?["logicalName"]?.GetValue<string>() == "statuscode")?.AsObject();
        Assert.IsNotNull(statusCodeAttr);

        var options = statusCodeAttr["options"]?.AsArray();
        Assert.IsNotNull(options);
        Assert.AreEqual(3, options.Count);

        var draft = options.Single(o => o?["value"]?.GetValue<int>() == 1)!.AsObject();
        var posted = options.Single(o => o?["value"]?.GetValue<int>() == 2)!.AsObject();
        var ready = options.Single(o => o?["value"]?.GetValue<int>() == 288720001)!.AsObject();

        CollectionAssert.AreEqual(new[] { 288720001 }, draft["allowedTransitions"]!.AsArray().Select(n => n!.GetValue<int>()).ToArray());
        CollectionAssert.AreEqual(new[] { 2 }, ready["allowedTransitions"]!.AsArray().Select(n => n!.GetValue<int>()).ToArray());
        CollectionAssert.AreEqual(Array.Empty<int>(), posted["allowedTransitions"]!.AsArray().Select(n => n!.GetValue<int>()).ToArray());
    }

    // ──────────────────────────────────────────────
    // Input schema & docs://schema_tools_guide
    // ──────────────────────────────────────────────

    [TestMethod]
    public void ManageSchemaInputSchema_ExposesEnforceStateTransitionsAndAllowedTransitions()
    {
        var services = new ServiceCollection();
        services.AddMcpServer().WithToolsFromAssembly(typeof(McpServerHost).Assembly);
        services.PostConfigure<McpServerOptions>(options =>
            McpServerHost.ConfigureToolCatalog(options, McpServerHost.GetToolCatalog()));
        using var sp = services.BuildServiceProvider();
        var tools = sp.GetRequiredService<IOptions<McpServerOptions>>().Value.ToolCollection!;
        var manageSchema = tools.Single(t => t.ProtocolTool.Name == "manage_schema").ProtocolTool;

        var schema = JsonNode.Parse(manageSchema.InputSchema.GetRawText())!.AsObject();
        var payloadProps = schema["properties"]!["payload"]!["properties"]!.AsObject();

        Assert.IsNotNull(payloadProps["enforce_state_transitions"], "manage_schema payload must expose enforce_state_transitions.");
        foreach (var optPropName in new[] { "options", "add_options", "update_options" })
        {
            var optSchema = payloadProps[optPropName]!.AsObject();
            var itemProps = optSchema["items"]!["properties"]!.AsObject();
            Assert.IsNotNull(itemProps["allowed_transitions"], $"manage_schema payload.{optPropName} item schema must expose allowed_transitions.");
        }
    }

    // ──────────────────────────────────────────────
    // Helpers
    // ──────────────────────────────────────────────

    private static StatusAttributeMetadata BuildInvoiceStatusAttribute()
    {
        return new StatusAttributeMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "statuscode",
            SchemaName = "StatusCode",
            DisplayName = new Label("Status Reason", 1033),
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new StatusOptionMetadata { Value = 1, State = 0, Label = new Label("Draft", 1033) },
                new StatusOptionMetadata { Value = 288720001, State = 0, Label = new Label("Ready for Posting", 1033) },
                new StatusOptionMetadata { Value = 2, State = 1, Label = new Label("Posted", 1033) }
            })
        };
    }

    private static EntityMetadata BuildInvoiceEntity(AttributeMetadata attr, bool enforceTransitions)
    {
        var entity = new EntityMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = InvoiceEntity,
            SchemaName = "ab_Invoice",
            DisplayName = new Label("Invoice", 1033),
            DisplayCollectionName = new Label("Invoices", 1033),
            OwnershipType = OwnershipTypes.UserOwned
        };
        StatusTransitionHelper.SetEnforceStateTransitions(entity, enforceTransitions);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(entity, new[] { attr });
        return entity;
    }

    private static void SetupStatusColumnFake(
        FakeSdkClient fake,
        EntityMetadata entityMeta,
        StatusAttributeMetadata statusAttr,
        Func<InsertStatusValueRequest, int>? onInsertStatus = null,
        Action<UpdateOptionValueRequest>? onUpdateOption = null,
        Action<UpdateAttributeRequest>? onUpdateAttr = null,
        Action<PublishXmlRequest>? onPublish = null)
    {
        fake.OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "organization"
            ? new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } })
            : new EntityCollection();

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            RetrieveAttributeRequest => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = statusAttr } },
            InsertStatusValueRequest ins => new InsertStatusValueResponse
            {
                Results = { ["NewOptionValue"] = onInsertStatus != null ? onInsertStatus(ins) : (ins.Value ?? 288720009) }
            },
            UpdateOptionValueRequest upd => Capture(upd, () =>
            {
                onUpdateOption?.Invoke(upd);
                return new UpdateOptionValueResponse();
            }),
            UpdateAttributeRequest ua => Capture(ua, () =>
            {
                onUpdateAttr?.Invoke(ua);
                return new UpdateAttributeResponse();
            }),
            PublishXmlRequest pub => Capture(pub, () =>
            {
                onPublish?.Invoke(pub);
                return new PublishXmlResponse();
            }),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };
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

    private static OrganizationResponse Capture<T>(T req, Func<OrganizationResponse> factory) where T : OrganizationRequest
    {
        Assert.IsNotNull(req);
        return factory();
    }

    private static JsonObject GetStructuredJson(CallToolResult result)
    {
        Assert.IsNotNull(result.StructuredContent, "Expected StructuredContent.");
        var node = JsonNode.Parse(result.StructuredContent.Value.GetRawText()) as JsonObject;
        Assert.IsNotNull(node);
        return node;
    }
}
