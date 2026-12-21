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
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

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

    [TestMethod]
    public void ParseAllowedTransitions_HandlesWrappedTransitionDataElement()
    {
        var xml = "<TransitionData><allowedtransitions xmlns=\"http://schemas.microsoft.com/crm/2009/WebServices\"><allowedtransition sourcestatusid=\"1\" tostatusid=\"2\" /></allowedtransitions></TransitionData>";
        var parsed = StatusTransitionHelper.ParseAllowedTransitions(xml);

        CollectionAssert.AreEqual(new[] { 2 }, parsed);
    }

    // ──────────────────────────────────────────────
    // customizations.xml & minimal solution ZIP generation
    // ──────────────────────────────────────────────

    [TestMethod]
    public void BuildCustomizationsXml_PreservesColorsLabelsDescriptionsStatesAndUpdatesTransitions()
    {
        var draftLabel = new Label("Draft", 1033);
        draftLabel.LocalizedLabels.Add(new LocalizedLabel("Nháp", 1066));
        var draftDesc = new Label("Initial draft state", 1033);

        var statusAttr = new StatusAttributeMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "statuscode",
            SchemaName = "StatusCode",
            DisplayName = new Label("Status Reason", 1033),
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new StatusOptionMetadata
                {
                    Value = 1,
                    State = 0,
                    Color = "#0066CC",
                    Label = draftLabel,
                    Description = draftDesc
                },
                new StatusOptionMetadata
                {
                    Value = 288720001,
                    State = 0,
                    Color = "#FFA500",
                    Label = new Label("Ready for Posting", 1033),
                    TransitionData = StatusTransitionHelper.BuildTransitionDataXml(288720001, [2])
                },
                new StatusOptionMetadata
                {
                    Value = 2,
                    State = 1,
                    Color = "#228B22",
                    Label = new Label("Posted", 1033)
                }
            })
            {
                Name = "ab_invoice_statuscode"
            }
        };

        var entity = BuildInvoiceEntity(statusAttr, enforceTransitions: false);
        var updates = new Dictionary<int, List<int>>
        {
            [1] = [288720001],
            [2] = []
        };

        var zipBytes = StatusTransitionSolutionHelper.BuildMinimalSolutionZip(
            entity,
            statusAttr,
            enforceStateTransitions: true,
            transitionUpdates: updates,
            defaultLanguageCode: 1033);

        using var ms = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        Assert.IsNotNull(archive.GetEntry("[Content_Types].xml"));
        var solutionEntry = archive.GetEntry("solution.xml");
        var customEntry = archive.GetEntry("customizations.xml");
        Assert.IsNotNull(solutionEntry);
        Assert.IsNotNull(customEntry);

        var solutionDoc = XDocument.Load(solutionEntry!.Open());
        Assert.AreEqual("devkit_temp", solutionDoc.Descendants("UniqueName").First().Value);
        Assert.AreEqual("DEVKIT_TEMP", solutionDoc.Descendants("SolutionManifest").First().Element("LocalizedNames")!.Element("LocalizedName")!.Attribute("description")?.Value);
        Assert.AreEqual("0", solutionDoc.Descendants("Managed").First().Value);
        var rootComp = solutionDoc.Descendants("RootComponent").Single();
        Assert.AreEqual("1", rootComp.Attribute("type")?.Value);
        Assert.AreEqual(InvoiceEntity, rootComp.Attribute("schemaName")?.Value);
        Assert.AreEqual("2", rootComp.Attribute("behavior")?.Value);

        var customDoc = XDocument.Load(customEntry!.Open());
        Assert.AreEqual("1", customDoc.Descendants("EnforceStateTransitions").Single().Value);

        var statuses = customDoc.Descendants("status").ToList();
        Assert.AreEqual(3, statuses.Count);

        // Draft (updated transitions as XML attribute, preserved color, multi-language labels, description, state)
        var draftEl = statuses.Single(s => s.Attribute("value")?.Value == "1");
        Assert.AreEqual("0", draftEl.Attribute("state")?.Value);
        Assert.AreEqual("#0066CC", draftEl.Attribute("Color")?.Value);
        Assert.IsNull(draftEl.Element("TransitionData"), "TransitionData must be an XML attribute on <status>, not a child element.");
        var draftLabels = draftEl.Element("labels")!.Elements("label").ToList();
        Assert.AreEqual(2, draftLabels.Count);
        Assert.IsTrue(draftLabels.Any(l => l.Attribute("languagecode")?.Value == "1033" && l.Attribute("description")?.Value == "Draft"));
        Assert.IsTrue(draftLabels.Any(l => l.Attribute("languagecode")?.Value == "1066" && l.Attribute("description")?.Value == "Nháp"));
        var draftDescEl = draftEl.Element("Descriptions")!.Elements("Description").Single();
        Assert.AreEqual("Initial draft state", draftDescEl.Attribute("description")?.Value);
        CollectionAssert.AreEqual(new[] { 288720001 }, StatusTransitionHelper.ParseAllowedTransitions(draftEl.Attribute("TransitionData")?.Value));

        // Ready for Posting (not in updates -> existing TransitionData preserved as attribute!)
        var readyEl = statuses.Single(s => s.Attribute("value")?.Value == "288720001");
        Assert.AreEqual("0", readyEl.Attribute("state")?.Value);
        Assert.AreEqual("#FFA500", readyEl.Attribute("Color")?.Value);
        Assert.IsNull(readyEl.Element("TransitionData"));
        CollectionAssert.AreEqual(new[] { 2 }, StatusTransitionHelper.ParseAllowedTransitions(readyEl.Attribute("TransitionData")?.Value));

        // Posted (terminal [] -> empty <allowedtransitions xmlns="..." /> in TransitionData attribute)
        var postedEl = statuses.Single(s => s.Attribute("value")?.Value == "2");
        Assert.AreEqual("1", postedEl.Attribute("state")?.Value);
        Assert.AreEqual("#228B22", postedEl.Attribute("Color")?.Value);
        Assert.IsNull(postedEl.Element("TransitionData"));
        var postedTransitionAttr = postedEl.Attribute("TransitionData")?.Value;
        Assert.IsNotNull(postedTransitionAttr);
        var postedAllowed = XElement.Parse(postedTransitionAttr!);
        Assert.AreEqual("allowedtransitions", postedAllowed.Name.LocalName);
        Assert.AreEqual(StatusTransitionHelper.TransitionNamespace, postedAllowed.Name.NamespaceName);
        Assert.AreEqual(0, postedAllowed.Elements().Count());
    }

    // ──────────────────────────────────────────────
    // Pre-import validation (Active -> Inactive reachability)
    // ──────────────────────────────────────────────

    [TestMethod]
    public void ValidateTransitions_RejectsActiveStatusWithNoPathToInactive_WhenEnforced()
    {
        var statusAttr = BuildInvoiceStatusAttribute();
        // Draft (1, Active) -> Ready (288720001, Active) -> Draft (1, Active) [cycle, no path to Posted (2, Inactive)]
        var updates = new Dictionary<int, List<int>>
        {
            [1] = [288720001],
            [288720001] = [1],
            [2] = []
        };

        var (error, hint) = StatusTransitionSolutionHelper.ValidateTransitions(
            InvoiceEntity, statusAttr, enforceStateTransitions: true, updates);

        Assert.IsNotNull(error);
        StringAssert.Contains(error, "Active (state=0)");
        StringAssert.Contains(error, "Inactive (state=1)");
        StringAssert.Contains(error, "Draft");
        StringAssert.Contains(error, "Ready for Posting");
        Assert.IsNotNull(hint);
    }

    [TestMethod]
    public void ValidateTransitions_AcceptsMultiHopActiveToInactivePath_WhenEnforced()
    {
        var statusAttr = BuildInvoiceStatusAttribute();
        // Draft (1, Active) -> Ready (288720001, Active) -> Posted (2, Inactive)
        var updates = new Dictionary<int, List<int>>
        {
            [1] = [288720001],
            [288720001] = [2],
            [2] = []
        };

        var (error, _) = StatusTransitionSolutionHelper.ValidateTransitions(
            InvoiceEntity, statusAttr, enforceStateTransitions: true, updates);

        Assert.IsNull(error);
    }

    [TestMethod]
    public void ValidateTransitions_AllowsNoPathToInactive_WhenNotEnforced()
    {
        var statusAttr = BuildInvoiceStatusAttribute();
        var updates = new Dictionary<int, List<int>>
        {
            [1] = []
        };

        var (error, _) = StatusTransitionSolutionHelper.ValidateTransitions(
            InvoiceEntity, statusAttr, enforceStateTransitions: false, updates);

        Assert.IsNull(error);
    }

    // ──────────────────────────────────────────────
    // manage_schema(resource='table') enforce_state_transitions
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task ManageSchemaTable_CreateWithEnforceStateTransitions_SetsEntityMetadataFlag()
    {
        using var fake = new FakeSdkClient();
        CreateEntityRequest? capturedCreate = null;
        var createdId = Guid.NewGuid();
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
                return new CreateEntityResponse { Results = { ["EntityId"] = createdId } };
            }),
            RetrieveEntityRequest r => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = r.LogicalName, MetadataId = createdId, EntitySetName = "ab_invoices" } }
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
    public async Task ManageSchemaTable_UpdateEnforceStateTransitions_ImportsMinimalSolutionAndPublishes()
    {
        using var fake = new FakeSdkClient();
        ImportSolutionRequest? capturedImport = null;
        UpdateEntityRequest? capturedUpdate = null;
        PublishXmlRequest? capturedPublish = null;
        var retrieveEntityCallsAfterPublish = 0;

        var statusAttr = BuildInvoiceStatusAttributeWithValidTransitions();
        var existingEntity = BuildInvoiceEntity(statusAttr, enforceTransitions: false);

        fake.OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "organization"
            ? new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } })
            : new EntityCollection();

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { existingEntity } } },
            RetrieveEntityRequest => Capture(req, () =>
            {
                if (capturedPublish != null)
                    retrieveEntityCallsAfterPublish++;
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = existingEntity } };
            }),
            RetrieveAttributeRequest => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = statusAttr } },
            UpdateEntityRequest u => Capture(u, () =>
            {
                capturedUpdate = u;
                return new UpdateEntityResponse();
            }),
            ImportSolutionRequest imp => Capture(imp, () =>
            {
                capturedImport = imp;
                ApplyImportedSolutionToFakeMetadata(imp.CustomizationFile, existingEntity, statusAttr);
                return new ImportSolutionResponse();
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
        Assert.IsNull(capturedUpdate, "EnforceStateTransitions-only update should use minimal solution import, not UpdateEntityRequest.");
        Assert.IsNotNull(capturedImport, "Expected ImportSolutionRequest with minimal unmanaged solution ZIP.");
        Assert.IsNotNull(capturedPublish);
        Assert.AreEqual(1, retrieveEntityCallsAfterPublish, "Should re-read EntityMetadata after PublishXml to verify persistence.");

        var structured = GetStructuredJson(result);
        Assert.AreEqual("updated", structured["status"]?.GetValue<string>());
        Assert.AreEqual(true, structured["enforceStateTransitions"]?.GetValue<bool>());
        Assert.AreEqual("false", structured["changes"]?["enforceStateTransitions"]?["oldValue"]?.GetValue<string>());
        Assert.AreEqual("true", structured["changes"]?["enforceStateTransitions"]?["newValue"]?.GetValue<string>());
    }

    [TestMethod]
    public async Task ManageSchemaTable_UpdateEnforceStateTransitions_RejectsWhenActiveHasNoPathToInactive()
    {
        using var fake = new FakeSdkClient();
        ImportSolutionRequest? capturedImport = null;

        // Status options have no transitions defined at all
        var statusAttr = BuildInvoiceStatusAttribute();
        var existingEntity = BuildInvoiceEntity(statusAttr, enforceTransitions: false);

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { existingEntity } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = existingEntity } },
            RetrieveAttributeRequest => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = statusAttr } },
            ImportSolutionRequest imp => Capture(imp, () =>
            {
                capturedImport = imp;
                return new ImportSolutionResponse();
            }),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));

        var result = await schemaTool.InvokeAsync(
            resource: "table",
            action: "update",
            name: InvoiceEntity,
            payload: new JsonObject { ["enforce_state_transitions"] = true });

        Assert.IsTrue(result.IsError == true, "Must fail fast when Active statuses have no path to Inactive.");
        Assert.IsNull(capturedImport, "ImportSolutionRequest must not be executed when validation fails.");
        var text = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";
        StringAssert.Contains(text, "Active (state=0)");
        StringAssert.Contains(text, "Inactive (state=1)");
    }

    [TestMethod]
    public async Task ManageSchemaTable_UpdateEnforceStateTransitions_FailsClearlyWhenDataverseDoesNotPersist()
    {
        using var fake = new FakeSdkClient();
        ImportSolutionRequest? capturedImport = null;
        PublishXmlRequest? capturedPublish = null;

        var statusAttr = BuildInvoiceStatusAttributeWithValidTransitions();
        var existingEntity = BuildInvoiceEntity(statusAttr, enforceTransitions: false);

        fake.OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "organization"
            ? new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } })
            : new EntityCollection();

        // Simulate Dataverse not persisting EnforceStateTransitions after import
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { existingEntity } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = existingEntity } },
            RetrieveAttributeRequest => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = statusAttr } },
            ImportSolutionRequest imp => Capture(imp, () =>
            {
                capturedImport = imp;
                return new ImportSolutionResponse();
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

        Assert.IsNotNull(capturedImport);
        Assert.IsNotNull(capturedPublish);
        Assert.IsTrue(result.IsError == true, "Must fail clearly when Dataverse does not persist EnforceStateTransitions.");
        var text = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";
        StringAssert.Contains(text, "did not persist");
        StringAssert.Contains(text, "requested true");
        StringAssert.Contains(text, "false");
        var structured = GetStructuredJson(result);
        Assert.AreEqual("verification_failed", structured["details"]?["status"]?.GetValue<string>());
    }

    // ──────────────────────────────────────────────
    // manage_schema(resource='column') statuscode allowed_transitions
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task ManageSchemaColumn_StatusCode_UpdateOptionsWithAllowedTransitionsAndEnforce_ImportsSolutionAndVerifies()
    {
        using var fake = new FakeSdkClient();
        var statusAttr = BuildInvoiceStatusAttribute();
        var entityMeta = BuildInvoiceEntity(statusAttr, enforceTransitions: false);
        var updateOptionCalls = 0;
        ImportSolutionRequest? capturedImport = null;
        PublishXmlRequest? capturedPublish = null;

        SetupStatusColumnFake(fake, entityMeta, statusAttr,
            onUpdateOption: _ => updateOptionCalls++,
            onImportSolution: imp =>
            {
                capturedImport = imp;
                ApplyImportedSolutionToFakeMetadata(imp.CustomizationFile, entityMeta, statusAttr);
            },
            onPublish: p => capturedPublish = p);

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            ["enforce_state_transitions"] = true,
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
        Assert.IsNotNull(capturedImport, "Expected ImportSolutionRequest with minimal unmanaged solution ZIP.");
        Assert.IsNotNull(capturedPublish, "Expected table publish after transition update.");
        Assert.AreEqual(true, entityMeta.EnforceStateTransitions);

        var draft = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 1);
        var ready = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 288720001);
        var posted = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 2);

        CollectionAssert.AreEqual(new[] { 288720001 }, StatusTransitionHelper.ParseAllowedTransitions(draft.TransitionData));
        CollectionAssert.AreEqual(new[] { 2 }, StatusTransitionHelper.ParseAllowedTransitions(ready.TransitionData));
        CollectionAssert.AreEqual(Array.Empty<int>(), StatusTransitionHelper.ParseAllowedTransitions(posted.TransitionData));
    }

    [TestMethod]
    public async Task ManageSchemaColumn_StatusCode_AddOptionsWithAllowedTransitions_InsertsAndImportsSolution()
    {
        using var fake = new FakeSdkClient();
        var statusAttr = BuildInvoiceStatusAttributeWithValidTransitions();
        var entityMeta = BuildInvoiceEntity(statusAttr, enforceTransitions: true);
        InsertStatusValueRequest? capturedInsert = null;
        ImportSolutionRequest? capturedImport = null;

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
            onImportSolution: imp =>
            {
                capturedImport = imp;
                ApplyImportedSolutionToFakeMetadata(imp.CustomizationFile, entityMeta, statusAttr);
            });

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
        Assert.IsNotNull(capturedImport);

        var approved = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 288720002);
        CollectionAssert.AreEqual(new[] { 2 }, StatusTransitionHelper.ParseAllowedTransitions(approved.TransitionData));
    }

    [TestMethod]
    public async Task ManageSchemaColumn_StatusCode_OptionsPayload_UpdatesExistingAndInsertsNewWithTransitions()
    {
        using var fake = new FakeSdkClient();
        var statusAttr = BuildInvoiceStatusAttributeWithValidTransitions();
        var entityMeta = BuildInvoiceEntity(statusAttr, enforceTransitions: true);
        var insertedValues = new List<int>();
        ImportSolutionRequest? capturedImport = null;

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
            onImportSolution: imp =>
            {
                capturedImport = imp;
                ApplyImportedSolutionToFakeMetadata(imp.CustomizationFile, entityMeta, statusAttr);
            });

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
        Assert.IsNotNull(capturedImport);

        var draft = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 1);
        var reviewed = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 288720003);
        CollectionAssert.AreEqual(new[] { 288720003 }, StatusTransitionHelper.ParseAllowedTransitions(draft.TransitionData));
        CollectionAssert.AreEqual(new[] { 2 }, StatusTransitionHelper.ParseAllowedTransitions(reviewed.TransitionData));
    }

    [TestMethod]
    public async Task ManageSchemaColumn_StatusCode_VerificationFailsLoudlyWhenTransitionDataDoesNotPersist()
    {
        using var fake = new FakeSdkClient();
        var statusAttr = BuildInvoiceStatusAttribute();
        var entityMeta = BuildInvoiceEntity(statusAttr, enforceTransitions: false);
        ImportSolutionRequest? capturedImport = null;

        // Do NOT apply the imported solution to fake metadata -> simulates Dataverse not persisting
        SetupStatusColumnFake(fake, entityMeta, statusAttr,
            onImportSolution: imp => capturedImport = imp);

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            ["update_options"] = new JsonArray
            {
                new JsonObject { ["value"] = 1, ["allowed_transitions"] = new JsonArray(2) }
            }
        };

        var result = await schemaTool.InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: InvoiceEntity,
            name: "statuscode",
            payload: payload);

        Assert.IsNotNull(capturedImport);
        Assert.IsTrue(result.IsError == true, "Must fail loudly when TransitionData does not persist.");
        var structured = GetStructuredJson(result);
        Assert.AreEqual("verification_failed", structured["details"]?["status"]?.GetValue<string>());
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

    [TestMethod]
    public async Task ManageSchemaColumn_NonStatusPicklist_RejectsEnforceStateTransitions()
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
        var result = await schemaTool.InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: InvoiceEntity,
            name: "ab_priority",
            payload: new JsonObject { ["enforce_state_transitions"] = true });

        Assert.IsTrue(result.IsError);
        var text = result.Content.OfType<TextContentBlock>().First().Text;
        StringAssert.Contains(text, "enforce_state_transitions");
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
        // Terminal status with empty string TransitionData when EnforceStateTransitions=true should still expose []
        ((StatusOptionMetadata)statusAttr.OptionSet.Options[2]).TransitionData = "";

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
        Assert.IsNotNull(payloadProps["status_transitions"], "manage_schema payload must expose status_transitions for multi-entity batch.");
        foreach (var optPropName in new[] { "options", "add_options", "update_options" })
        {
            var optSchema = payloadProps[optPropName]!.AsObject();
            var itemProps = optSchema["items"]!["properties"]!.AsObject();
            Assert.IsNotNull(itemProps["allowed_transitions"], $"manage_schema payload.{optPropName} item schema must expose allowed_transitions.");
        }
    }

    [TestMethod]
    public void ResolvePublisher_ReusesExistingDevkitPublisher_AndFallsBackToDefault()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "publisher"
            ? new EntityCollection(new List<Entity>
            {
                new("publisher", Guid.NewGuid())
                {
                    ["uniquename"] = "devkit",
                    ["friendlyname"] = "Existing DevKit Publisher",
                    ["customizationprefix"] = "dk",
                    ["customizationoptionvalueprefix"] = 55555
                }
            })
            : new EntityCollection();

        var resolved = StatusTransitionSolutionHelper.ResolvePublisher(fake.Client);
        Assert.AreEqual("devkit", resolved.UniqueName);
        Assert.AreEqual("Existing DevKit Publisher", resolved.FriendlyName);
        Assert.AreEqual("dk", resolved.CustomizationPrefix);
        Assert.AreEqual(55555, resolved.CustomizationOptionValuePrefix);

        // Fallback when publisher does not exist yet
        using var emptyFake = new FakeSdkClient();
        emptyFake.OnRetrieveMultiple = _ => new EntityCollection();
        var fallback = StatusTransitionSolutionHelper.ResolvePublisher(emptyFake.Client);
        Assert.AreEqual("devkit", fallback.UniqueName);
        Assert.AreEqual("DEVKIT", fallback.FriendlyName);
        Assert.AreEqual("devkit", fallback.CustomizationPrefix);
        Assert.AreEqual(77777, fallback.CustomizationOptionValuePrefix);
    }

    [TestMethod]
    [DataRow("create", "status_transitions", false)]
    [DataRow(" CREATE ", "status_transitions", true)]
    [DataRow("create", "statusTransitions", false)]
    [DataRow("update", "status_transitions", true)]
    [DataRow("upsert", "status_transitions", true)]
    [DataRow(null, "status_transitions", true)]
    [DataRow("update", "statusTransitions", true)]
    [DataRow("upsert", "statusTransitions", true)]
    [DataRow(null, "statusTransitions", true)]
    public async Task ManageSchemaTable_StatusTransitionsBatch_RejectsCreateBeforeImport(
        string? action, string key, bool dryRun)
    {
        using var fake = new FakeSdkClient();
        var status = BuildInvoiceStatusAttribute();
        var imports = 0;
        var publishes = 0;
        SetupStatusColumnFake(fake, BuildInvoiceEntity(status, enforceTransitions: false), status,
            onImportSolution: _ => imports++, onPublish: _ => publishes++);
        var resolver = CreateResolver(fake, dryRun);
        var payload = new JsonObject
        {
            [key] = new JsonArray(new JsonObject { ["entity_name"] = InvoiceEntity, ["enforce_state_transitions"] = false })
        };
        var result = await new ManageSchemaTool(resolver).InvokeAsync(resource: "table", action: action,
            name: action == "update" ? InvoiceEntity : null, payload: payload);
        var text = result.Content.OfType<TextContentBlock>().First().Text;

        Assert.AreEqual(0, imports, text);
        Assert.AreEqual(0, publishes, text);
        if (string.Equals(action?.Trim(), "create", StringComparison.OrdinalIgnoreCase))
        {
            Assert.IsTrue(result.IsError == true, text);
            StringAssert.Contains(text, "payload.status_transitions");
            StringAssert.Contains(text, "action='create'");
            A.CallTo(() => resolver.ResolveAsync(A<string?>._, A<CancellationToken>._)).MustNotHaveHappened();
        }
        else
        {
            Assert.IsFalse(result.IsError == true, text);
            StringAssert.Contains(text, "Would UPDATE status reason transitions");
            Assert.AreEqual("not_executed", GetStructuredJson(result)["status"]?.GetValue<string>());
        }
    }

    [TestMethod]
    [DataRow("status_transitions", "entity_name", "enforce_state_transitions", "update_options", "allowed_transitions")]
    [DataRow("statusTransitions", "entityName", "enforceStateTransitions", "updateOptions", "allowedTransitions")]
    [DataRow("status_transitions", "entity_name", "enforce_state_transitions", "updateOptions", "allowed_transitions")]
    [DataRow("statusTransitions", "entity_name", "enforceStateTransitions", "update_options", "allowed_transitions")]
    [DataRow("status_transitions", "entityName", "enforce_state_transitions", "update_options", "allowedTransitions")]
    [DataRow("statusTransitions", "name", "enforce_state_transitions", "updateOptions", "allowedTransitions")]
    [DataRow("statusTransitions", "logicalName", "enforceStateTransitions", "update_options", "allowedTransitions")]
    [DataRow("STATUS_TRANSITIONS", "logical_name", "EnforceStateTransitions", "UPDATE_OPTIONS", "AllowedTransitions")]
    public async Task ManageSchemaTable_StatusTransitionsBatch_PersistsBothChanges(
        string batchKey, string entityKey, string enforceKey, string optionsKey, string allowedKey)
    {
        using var fake = new FakeSdkClient();
        var status = BuildInvoiceStatusAttributeWithValidTransitions();
        var entity = BuildInvoiceEntity(status, enforceTransitions: true);
        int imports = 0, publishes = 0;
        SetupStatusColumnFake(fake, entity, status, onImportSolution: request =>
        {
            imports++;
            ApplyImportedSolutionToFakeMetadata(request.CustomizationFile, entity, status);
        }, onPublish: _ => publishes++);
        var item = new JsonObject
        {
            [entityKey] = InvoiceEntity,
            [enforceKey] = false,
            [optionsKey] = new JsonArray(
                new JsonObject { ["value"] = 1, [allowedKey] = new JsonArray("Posted") },
                new JsonObject { ["label"] = "Ready for Posting", [allowedKey] = new JsonArray() })
        };
        var result = await new ManageSchemaTool(CreateResolver(fake)).InvokeAsync(
            resource: "table", action: "update", payload: new JsonObject { [batchKey] = new JsonArray(item) });

        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().First().Text);
        Assert.AreEqual(1, imports);
        Assert.AreEqual(1, publishes);
        // Verify the imported metadata, including the explicit false and the empty outgoing list.
        Assert.AreEqual(false, entity.EnforceStateTransitions);
        var options = status.OptionSet.Options.OfType<StatusOptionMetadata>().ToDictionary(o => o.Value!.Value);
        CollectionAssert.AreEqual(new[] { 2 }, StatusTransitionHelper.ParseAllowedTransitions(options[1].TransitionData));
        CollectionAssert.AreEqual(Array.Empty<int>(), StatusTransitionHelper.ParseAllowedTransitions(options[288720001].TransitionData));
    }

    [TestMethod]
    [DataRow("""{"entity_name":"ab_invoice","entityName":"other"}""", "entity_name")]
    [DataRow("""{"entity_name":"ab_invoice","logicalName":"other"}""", "entity_name")]
    [DataRow("""{"enforce_state_transitions":false,"enforceStateTransitions":true}""", "enforce_state_transitions")]
    [DataRow("""{"updateOptions":[],"update_options":[]}""", "update_options")]
    [DataRow("""{"updateOptions":[{"value":1,"allowedTransitions":[2],"allowed_transitions":[]}]}""", "allowed_transitions")]
    [DataRow("""{"updateOptions":[{"value":1,"VALUE":2,"allowedTransitions":[]}]}""", "value")]
    [DataRow("""{"updateOptions":[{"label":"Draft","LABEL":"Posted","allowedTransitions":[]}]}""", "label")]
    [DataRow("""{"updateOptons":[]}""", "updateOptons")]
    [DataRow("""{"updateOptions":[{"value":1,"allowedTransitions":[2],"typo":true}]}""", "typo")]
    [DataRow("""{"enforceStateTransitions":null}""", "enforce_state_transitions")]
    [DataRow("""{"updateOptions":null}""", "update_options")]
    [DataRow("""{"updateOptions":[{"value":1,"allowedTransitions":null}]}""", "allowed_transitions")]
    [DataRow("""{"updateOptions":[{"value":1,"label":"Posted","allowedTransitions":[2]}]}""", "label")]
    [DataRow("""{"updateOptions":[{"value":1,"allowedTransitions":[2]},{"value":2,"allowedTransitions":[],"typo":true}]}""", "update_options[1]")]
    [DataRow("""{"updateOptions":[{"label":123,"allowedTransitions":[]}]}""", "label")]
    [DataRow("""{"entityName":false}""", "entity_name")]
    [DataRow("""{"updateOptions":[{"value":1,"allowedTransitions":[2]},{"label":"Draft","allowedTransitions":[]}]}""", "update_options[1]")]
    public async Task ManageSchemaTable_StatusTransitionsBatch_InvalidNestedFieldsNeverImport(string json, string field)
    {
        using var fake = new FakeSdkClient();
        var status = BuildInvoiceStatusAttributeWithValidTransitions();
        var entity = BuildInvoiceEntity(status, enforceTransitions: true);
        int imports = 0, publishes = 0;
        SetupStatusColumnFake(fake, entity, status, onImportSolution: _ => imports++, onPublish: _ => publishes++);
        var item = JsonNode.Parse(json)!.AsObject();
        if (!item.ContainsKey("entityName"))
            item.TryAdd("entity_name", InvoiceEntity);
        if (!item.ContainsKey("enforceStateTransitions"))
            item.TryAdd("enforce_state_transitions", false);
        var result = await new ManageSchemaTool(CreateResolver(fake)).InvokeAsync(
            resource: "table", action: "update", payload: new JsonObject { ["statusTransitions"] = new JsonArray(item) });

        Assert.AreEqual(0, imports);
        Assert.AreEqual(0, publishes);
        Assert.IsTrue(result.IsError == true);
        var text = result.Content.OfType<TextContentBlock>().First().Text;
        StringAssert.Contains(text, "payload.status_transitions[0]");
        StringAssert.Contains(text, field);
    }

    [TestMethod]
    [DataRow("status_transitions", "statusTransitions")]
    [DataRow("statusTransitions", "status_transitions")]
    public async Task ManageSchemaTable_StatusTransitionsBatch_RejectsConflictingAliases(string first, string second)
    {
        using var fake = new FakeSdkClient();
        var resolver = CreateResolver(fake);
        var payload = new JsonObject
        {
            [first] = new JsonArray(new JsonObject { ["entity_name"] = InvoiceEntity, ["enforce_state_transitions"] = true }),
            [second] = new JsonArray(new JsonObject { ["entity_name"] = InvoiceEntity, ["enforce_state_transitions"] = false })
        };
        var result = await new ManageSchemaTool(resolver).InvokeAsync(resource: "table", action: "update", payload: payload);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.Content.OfType<TextContentBlock>().First().Text, "Duplicate payload key 'status_transitions'");
        A.CallTo(() => resolver.ResolveAsync(A<string?>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [TestMethod]
    [DataRow("status_transitions")]
    [DataRow("statusTransitions")]
    public async Task ManageSchemaTable_StatusTransitionsBatch_ImportsMultipleEntitiesInSingleZipAndDeletesTempSolution(string key)
    {
        using var fake = new FakeSdkClient();
        const string orderEntity = "ab_order";
        var invoiceStatus = BuildInvoiceStatusAttribute();
        var invoiceMeta = BuildInvoiceEntity(invoiceStatus, enforceTransitions: false);

        var orderStatus = new StatusAttributeMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "statuscode",
            SchemaName = "StatusCode",
            DisplayName = new Label("Status Reason", 1033),
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new StatusOptionMetadata { Value = 1, State = 0, Label = new Label("Open", 1033) },
                new StatusOptionMetadata { Value = 2, State = 1, Label = new Label("Closed", 1033) }
            })
        };
        var orderMeta = new EntityMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = orderEntity,
            SchemaName = "ab_Order",
            DisplayName = new Label("Order", 1033),
            DisplayCollectionName = new Label("Orders", 1033),
            OwnershipType = OwnershipTypes.UserOwned
        };
        StatusTransitionHelper.SetEnforceStateTransitions(orderMeta, false);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(orderMeta, new AttributeMetadata[] { orderStatus });

        var tempSolutionId = Guid.NewGuid();
        var importCalls = 0;
        var publishCalls = 0;
        var deletedSolutionIds = new List<Guid>();
        byte[]? importedZip = null;
        string? publishXml = null;

        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "organization")
                    return new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } });
                if (qe.EntityName == "solution" && importCalls > 0)
                    return new EntityCollection(new List<Entity>
                    {
                        new("solution", tempSolutionId)
                        {
                            ["uniquename"] = "devkit_temp",
                            ["ismanaged"] = false
                        }
                    });
            }
            return new EntityCollection();
        };

        fake.OnDelete = (entityName, id) =>
        {
            if (entityName == "solution")
                deletedSolutionIds.Add(id);
        };

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { invoiceMeta, orderMeta } } },
            RetrieveEntityRequest r => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = r.LogicalName == orderEntity ? orderMeta : invoiceMeta }
            },
            RetrieveAttributeRequest r => new RetrieveAttributeResponse
            {
                Results = { ["AttributeMetadata"] = r.EntityLogicalName == orderEntity ? orderStatus : invoiceStatus }
            },
            ImportSolutionRequest imp => Capture(imp, () =>
            {
                importCalls++;
                importedZip = imp.CustomizationFile;
                ApplyImportedSolutionToFakeMetadata(imp.CustomizationFile, invoiceMeta, invoiceStatus);
                ApplyImportedSolutionToFakeMetadata(imp.CustomizationFile, orderMeta, orderStatus);
                return new ImportSolutionResponse();
            }),
            PublishXmlRequest pub => Capture(pub, () =>
            {
                publishCalls++;
                publishXml = pub.ParameterXml;
                return new PublishXmlResponse();
            }),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            [key] = new JsonArray
            {
                new JsonObject
                {
                    ["entity_name"] = InvoiceEntity,
                    ["enforce_state_transitions"] = true,
                    ["update_options"] = new JsonArray
                    {
                        new JsonObject { ["value"] = 1, ["allowed_transitions"] = new JsonArray(288720001) },
                        new JsonObject { ["value"] = 288720001, ["allowed_transitions"] = new JsonArray(2) },
                        new JsonObject { ["value"] = 2, ["allowed_transitions"] = new JsonArray() }
                    }
                },
                new JsonObject
                {
                    ["entityName"] = orderEntity,
                    ["enforceStateTransitions"] = true,
                    ["updateOptions"] = new JsonArray
                    {
                        new JsonObject { ["value"] = 1, ["label"] = "Open", ["allowedTransitions"] = new JsonArray(2) },
                        new JsonObject { ["value"] = 2, ["allowed_transitions"] = new JsonArray() }
                    }
                }
            },
            ["publish"] = true
        };

        var result = await schemaTool.InvokeAsync(
            resource: "table",
            action: "update",
            payload: payload);

        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        Assert.AreEqual(1, importCalls, "Batch must import all entities in a single ImportSolutionRequest.");
        Assert.AreEqual(1, publishCalls, "Batch must publish all entities in a single PublishXmlRequest.");
        CollectionAssert.AreEqual(new[] { tempSolutionId }, deletedSolutionIds, "Must auto-delete unmanaged devkit_temp solution after import.");
        StringAssert.Contains(publishXml!, $"<entity>{InvoiceEntity}</entity>");
        StringAssert.Contains(publishXml!, $"<entity>{orderEntity}</entity>");

        // Verify ZIP contains both entities and devkit_temp manifest
        using var ms = new MemoryStream(importedZip!);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        var solDoc = XDocument.Load(archive.GetEntry("solution.xml")!.Open());
        Assert.AreEqual("devkit_temp", solDoc.Descendants("UniqueName").First().Value);
        Assert.AreEqual(2, solDoc.Descendants("RootComponent").Count());

        var custDoc = XDocument.Load(archive.GetEntry("customizations.xml")!.Open());
        Assert.AreEqual(2, custDoc.Descendants("Entity").Count());

        var structured = GetStructuredJson(result);
        Assert.AreEqual("updated", structured["status"]?.GetValue<string>());
        Assert.AreEqual("devkit_temp", structured["tempSolution"]?.GetValue<string>());
        Assert.AreEqual(true, structured["tempSolutionDeleted"]?.GetValue<bool>());
        Assert.AreEqual(2, structured["count"]?.GetValue<int>());
    }

    [TestMethod]
    public void ResolveStatusOptionByLabel_RespectsUserThenBaseLanguageThenAnyLocalizedLabel_AndRejectsAmbiguous()
    {
        var draftLabel = new Label(new LocalizedLabel("Nháp", 1066), new[]
        {
            new LocalizedLabel("Nháp", 1066),
            new LocalizedLabel("Draft", 1033)
        });
        var postedLabel = new Label(new LocalizedLabel("Đã hạch toán", 1066), new[]
        {
            new LocalizedLabel("Đã hạch toán", 1066),
            new LocalizedLabel("Posted", 1033),
            new LocalizedLabel("転記済み", 1041)
        });

        var options = new List<StatusOptionMetadata>
        {
            new() { Value = 1, State = 0, Label = draftLabel },
            new() { Value = 2, State = 1, Label = postedLabel }
        };

        // Priority 1: UserLocalizedLabel (1066)
        var (v1, e1) = StatusTransitionHelper.ResolveStatusOptionByLabel(options, "Nháp", 1066, InvoiceEntity, "test");
        Assert.IsNull(e1);
        Assert.AreEqual(1, v1);

        // Priority 3: Any installed LocalizedLabel (1033 English and 1041 Japanese when org base is 1066)
        var (v2, e2) = StatusTransitionHelper.ResolveStatusOptionByLabel(options, "posted", 1066, InvoiceEntity, "test");
        Assert.IsNull(e2);
        Assert.AreEqual(2, v2);

        var (v3, e3) = StatusTransitionHelper.ResolveStatusOptionByLabel(options, "転記済み", 1066, InvoiceEntity, "test");
        Assert.IsNull(e3);
        Assert.AreEqual(2, v3);

        // Unknown label
        var (v4, e4) = StatusTransitionHelper.ResolveStatusOptionByLabel(options, "NonExistent", 1066, InvoiceEntity, "test");
        Assert.IsNull(v4);
        Assert.IsNotNull(e4);
        StringAssert.Contains(e4, "not found");

        // Ambiguous label across two options
        var ambiguousOptions = new List<StatusOptionMetadata>
        {
            new() { Value = 1, State = 0, Label = new Label("Pending", 1066) },
            new() { Value = 2, State = 1, Label = new Label("Pending", 1066) }
        };
        var (v5, e5) = StatusTransitionHelper.ResolveStatusOptionByLabel(ambiguousOptions, "Pending", 1066, InvoiceEntity, "test");
        Assert.IsNull(v5);
        Assert.IsNotNull(e5);
        StringAssert.Contains(e5, "ambiguous");
    }

    [TestMethod]
    public async Task ManageSchemaColumn_StatusCode_UpdateOptionsWithLabelReferences_ResolvesToIntegersAndImports()
    {
        using var fake = new FakeSdkClient();
        var statusAttr = BuildInvoiceStatusAttribute();
        var entityMeta = BuildInvoiceEntity(statusAttr, enforceTransitions: false);
        var updateOptionCalls = 0;
        ImportSolutionRequest? capturedImport = null;

        SetupStatusColumnFake(fake, entityMeta, statusAttr,
            onUpdateOption: _ => updateOptionCalls++,
            onImportSolution: imp =>
            {
                capturedImport = imp;
                ApplyImportedSolutionToFakeMetadata(imp.CustomizationFile, entityMeta, statusAttr);
            });

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            ["enforce_state_transitions"] = true,
            ["update_options"] = new JsonArray
            {
                new JsonObject { ["label"] = "Draft", ["allowed_transitions"] = new JsonArray("Ready for Posting") },
                new JsonObject { ["label"] = "Ready for Posting", ["allowed_transitions"] = new JsonArray("Posted") },
                new JsonObject { ["label"] = "Posted", ["allowed_transitions"] = new JsonArray() }
            }
        };

        var result = await schemaTool.InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: InvoiceEntity,
            name: "statuscode",
            payload: payload);

        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        Assert.AreEqual(0, updateOptionCalls, "Label-only transition updates must not send UpdateOptionValueRequest.");
        Assert.IsNotNull(capturedImport);

        var draft = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 1);
        var ready = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 288720001);
        var posted = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().Single(o => o.Value == 2);

        CollectionAssert.AreEqual(new[] { 288720001 }, StatusTransitionHelper.ParseAllowedTransitions(draft.TransitionData));
        CollectionAssert.AreEqual(new[] { 2 }, StatusTransitionHelper.ParseAllowedTransitions(ready.TransitionData));
        CollectionAssert.AreEqual(Array.Empty<int>(), StatusTransitionHelper.ParseAllowedTransitions(posted.TransitionData));
    }

    [TestMethod]
    public async Task ManageSchemaTable_StatusTransitionsBatch_RollsBackEnforceStateTransitions_WhenTransitionsDoNotPersist()
    {
        using var fake = new FakeSdkClient();
        var invoiceStatus = BuildInvoiceStatusAttribute();
        var invoiceMeta = BuildInvoiceEntity(invoiceStatus, enforceTransitions: false);
        var importCalls = 0;

        fake.OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "organization"
            ? new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } })
            : new EntityCollection();

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { invoiceMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = invoiceMeta } },
            RetrieveAttributeRequest => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = invoiceStatus } },
            ImportSolutionRequest imp => Capture(imp, () =>
            {
                importCalls++;
                // Simulate Dataverse persisting EnforceStateTransitions ONLY (ignoring TransitionData)
                using var ms = new MemoryStream(imp.CustomizationFile);
                using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
                var doc = XDocument.Load(archive.GetEntry("customizations.xml")!.Open());
                var enforceVal = doc.Descendants("EnforceStateTransitions").First().Value;
                StatusTransitionHelper.SetEnforceStateTransitions(invoiceMeta, enforceVal == "1");
                return new ImportSolutionResponse();
            }),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        var schemaTool = new ManageSchemaTool(CreateResolver(fake));
        var payload = new JsonObject
        {
            ["status_transitions"] = new JsonArray
            {
                new JsonObject
                {
                    ["entity_name"] = InvoiceEntity,
                    ["enforce_state_transitions"] = true,
                    ["update_options"] = new JsonArray
                    {
                        new JsonObject { ["value"] = 1, ["allowed_transitions"] = new JsonArray(288720001) },
                        new JsonObject { ["value"] = 288720001, ["allowed_transitions"] = new JsonArray(2) },
                        new JsonObject { ["value"] = 2, ["allowed_transitions"] = new JsonArray() }
                    }
                }
            }
        };

        var result = await schemaTool.InvokeAsync(resource: "table", action: "update", payload: payload);

        Assert.IsTrue(result.IsError == true, "Must fail verification when TransitionData does not persist.");
        Assert.AreEqual(2, importCalls, "Expected second rollback ImportSolutionRequest to revert EnforceStateTransitions.");
        Assert.AreEqual(false, invoiceMeta.EnforceStateTransitions, "EnforceStateTransitions must be rolled back to false so table is not left locked.");
        var structured = GetStructuredJson(result);
        Assert.AreEqual("verification_failed", structured["details"]?["status"]?.GetValue<string>());
        Assert.AreEqual(true, structured["details"]?["rolledBackEnforceStateTransitions"]?.GetValue<bool>());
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

    private static StatusAttributeMetadata BuildInvoiceStatusAttributeWithValidTransitions()
    {
        var attr = BuildInvoiceStatusAttribute();
        ((StatusOptionMetadata)attr.OptionSet.Options[0]).TransitionData = StatusTransitionHelper.BuildTransitionDataXml(1, [288720001]);
        ((StatusOptionMetadata)attr.OptionSet.Options[1]).TransitionData = StatusTransitionHelper.BuildTransitionDataXml(288720001, [2]);
        ((StatusOptionMetadata)attr.OptionSet.Options[2]).TransitionData = StatusTransitionHelper.BuildTransitionDataXml(2, Array.Empty<int>());
        return attr;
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

    private static void ApplyImportedSolutionToFakeMetadata(byte[] zipBytes, EntityMetadata entityMeta, StatusAttributeMetadata statusAttr)
    {
        using var ms = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        var customEntry = archive.GetEntry("customizations.xml");
        Assert.IsNotNull(customEntry, "Imported solution ZIP must contain customizations.xml.");

        var doc = XDocument.Load(customEntry!.Open());
        var targetEntityNode = doc.Descendants("Entity").FirstOrDefault(e =>
        {
            var n = e.Element("Name")?.Value;
            return string.Equals(n, entityMeta.SchemaName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, entityMeta.LogicalName, StringComparison.OrdinalIgnoreCase);
        });
        if (targetEntityNode == null)
            return;

        var enforceText = targetEntityNode.Descendants("EnforceStateTransitions").FirstOrDefault()?.Value;
        if (enforceText == "1")
            StatusTransitionHelper.SetEnforceStateTransitions(entityMeta, true);
        else if (enforceText == "0")
            StatusTransitionHelper.SetEnforceStateTransitions(entityMeta, false);

        foreach (var statusEl in targetEntityNode.Descendants("status"))
        {
            if (!int.TryParse(statusEl.Attribute("value")?.Value, out var val))
                continue;
            var opt = statusAttr.OptionSet.Options.OfType<StatusOptionMetadata>().FirstOrDefault(o => o.Value == val);
            if (opt == null)
                continue;
            // Real Dataverse reads TransitionData from the XML attribute on <status>
            var tdAttr = statusEl.Attribute("TransitionData")?.Value;
            if (tdAttr != null)
                opt.TransitionData = tdAttr;
        }
    }

    private static void SetupStatusColumnFake(
        FakeSdkClient fake,
        EntityMetadata entityMeta,
        StatusAttributeMetadata statusAttr,
        Func<InsertStatusValueRequest, int>? onInsertStatus = null,
        Action<UpdateOptionValueRequest>? onUpdateOption = null,
        Action<ImportSolutionRequest>? onImportSolution = null,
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
            ImportSolutionRequest imp => Capture(imp, () =>
            {
                onImportSolution?.Invoke(imp);
                return new ImportSolutionResponse();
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

    private static TRes Capture<TReq, TRes>(TReq _, Func<TRes> fn) => fn();

    private static JsonObject GetStructuredJson(CallToolResult result)
    {
        Assert.IsNotNull(result.StructuredContent, "Expected structured content.");
        return JsonNode.Parse(result.StructuredContent!.Value.GetRawText())!.AsObject();
    }
}
