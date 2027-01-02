#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Workflow;

[TestClass]
public sealed class BpfDefinitionCompilerTests
{
    private static readonly XNamespace NsDefault = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
    private static readonly XNamespace NsMcwb = "clr-namespace:Microsoft.Crm.Workflow.BusinessProcessFlowActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
    private static readonly XNamespace NsMcwo = "clr-namespace:Microsoft.Crm.Workflow.ObjectModel;assembly=Microsoft.Crm, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
    private static readonly XNamespace NsMva = "clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
    private static readonly XNamespace NsX = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace NsMxswa = "clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("sandbox", fake.Client, dryRun, null, fake.Client, fake.Client, null!, null!, null!);

    [TestMethod]
    public void ResolveBpfClassId_MapsAllDataverseAttributeTypesToExpectedOobClassIds()
    {
        Assert.AreEqual("4273EDBD-AC1D-40d3-9FB2-095C621B552D",
            BpfDefinitionCompiler.ResolveBpfClassId(new StringAttributeMetadata { LogicalName = "a", Format = StringFormat.Text }));
        Assert.AreEqual("E0DECE4B-6FC8-4A8F-A065-082708572369",
            BpfDefinitionCompiler.ResolveBpfClassId(new StringAttributeMetadata { LogicalName = "b", Format = StringFormat.TextArea }));
        Assert.AreEqual("E0DECE4B-6FC8-4A8F-A065-082708572369",
            BpfDefinitionCompiler.ResolveBpfClassId(new MemoAttributeMetadata { LogicalName = "c" }));
        Assert.AreEqual("270BD3DB-D9AF-4782-9025-509E298DEC0A",
            BpfDefinitionCompiler.ResolveBpfClassId(new LookupAttributeMetadata { LogicalName = "d" }));
        Assert.AreEqual("3EF39988-22BB-4F0B-BBBE-64B5A3748AEE",
            BpfDefinitionCompiler.ResolveBpfClassId(new PicklistAttributeMetadata { LogicalName = "e" }));
        Assert.AreEqual("3EF39988-22BB-4F0B-BBBE-64B5A3748AEE",
            BpfDefinitionCompiler.ResolveBpfClassId(new StatusAttributeMetadata { LogicalName = "f" }));
        Assert.AreEqual("5B773807-9FB2-42DB-97C3-7A91EFF8ADFF",
            BpfDefinitionCompiler.ResolveBpfClassId(new DateTimeAttributeMetadata { LogicalName = "g" }));
        Assert.AreEqual("67FAC785-CD58-4F9F-ABB3-4B7DDC6ED5ED",
            BpfDefinitionCompiler.ResolveBpfClassId(new BooleanAttributeMetadata { LogicalName = "h" }));
        Assert.AreEqual("C6D124CA-7EDA-4a60-AEA9-7FB8D318B68F",
            BpfDefinitionCompiler.ResolveBpfClassId(new IntegerAttributeMetadata { LogicalName = "i", Format = IntegerFormat.None }));
        Assert.AreEqual("C3EFE0C3-0EC6-42be-8349-CBD9079DFD8E",
            BpfDefinitionCompiler.ResolveBpfClassId(new DecimalAttributeMetadata { LogicalName = "j" }));
        Assert.AreEqual("533B9E00-756B-4312-95A0-DC888637AC78",
            BpfDefinitionCompiler.ResolveBpfClassId(new MoneyAttributeMetadata { LogicalName = "k" }));
    }

    [TestMethod]
    public void Compile_StructuredDefinition_GeneratesSynchronizedXamlAndClientData()
    {
        using var fake = CreateMetadataFake("abiz_document",
            new StringAttributeMetadata { LogicalName = "abiz_name", Format = StringFormat.Text },
            new MoneyAttributeMetadata { LogicalName = "abiz_amount" },
            new BooleanAttributeMetadata { LogicalName = "abiz_approved" });

        var defJson = """
            {
              "primary_entity": "abiz_document",
              "stages": [
                {
                  "stage_id": "stage-1",
                  "stage_name": "Draft",
                  "stage_category": "Qualify",
                  "primary_entity": "abiz_document",
                  "next_stage_id": "stage-2",
                  "order": 1,
                  "steps": [
                    { "attributeName": "abiz_name", "displayName": "Document Name", "isRequired": true },
                    { "attributeName": "abiz_amount", "displayName": "Amount", "isRequired": false, "isHidden": true }
                  ]
                },
                {
                  "stage_id": "stage-2",
                  "stage_name": "Posted",
                  "stage_category": "Close",
                  "primary_entity": "abiz_document",
                  "order": 2,
                  "steps": [
                    { "attributeName": "abiz_approved", "displayName": "Approved", "isRequired": true }
                  ]
                }
              ]
            }
            """;

        var compiled = BpfDefinitionCompiler.Compile(fake.Client, defJson, "abiz_document");
        Assert.IsTrue(compiled.IsSuccess, compiled.Error);
        Assert.AreEqual(2, compiled.StageCount);
        Assert.AreEqual(3, compiled.StepCount);
        Assert.IsNotNull(compiled.Xaml);
        Assert.IsNotNull(compiled.ClientData);

        // Verify Dataverse Workflow Runtime Engine XAML schema
        StringAssert.StartsWith(compiled.Xaml!, "<?xml version=\"1.0\" encoding=\"utf-16\"?>");
        var xamlDoc = XDocument.Parse(compiled.Xaml!);
        var rootEl = xamlDoc.Root!;
        var xClass = rootEl.Attribute(NsX + "Class")!.Value;
        StringAssert.StartsWith(xClass, "XrmWorkflow");

        // Namespaces + <x:Members> + VisualBasic.Settings
        Assert.AreEqual(NsMcwb.NamespaceName, rootEl.Attribute(XNamespace.Xmlns + "mcwb")!.Value);
        Assert.AreEqual(NsMcwo.NamespaceName, rootEl.Attribute(XNamespace.Xmlns + "mcwo")!.Value);
        Assert.IsNotNull(rootEl.Element(NsX + "Members"));
        Assert.AreEqual("Assembly references and imported namespaces for internal implementation",
            rootEl.Element(NsMva + "VisualBasic.Settings")!.Value);

        // First child of <mxswa:Workflow> must be RelationshipCollectionStep1
        var workflowEl = rootEl.Element(NsMxswa + "Workflow")!;
        var workflowChildren = workflowEl.Elements(NsMxswa + "ActivityReference").ToList();
        Assert.HasCount(3, workflowChildren); // RelationshipCollectionStep1 + EntityStep1 + EntityStep2
        Assert.AreEqual("RelationshipCollectionStep1", workflowChildren[0].Attribute("DisplayName")!.Value);
        Assert.AreEqual(
            "Microsoft.Crm.Workflow.BusinessProcessFlowActivities.StageRelationshipCollectionComposite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35",
            workflowChildren[0].Attribute("AssemblyQualifiedName")!.Value);

        // EntityComposite properties: <x:Null x:Key="RelationshipName" />, <x:Null x:Key="AttributeName" />, <x:Boolean x:Key="IsClosedLoop">False</x:Boolean>
        var entity1Props = workflowChildren[1].Element(NsMxswa + "ActivityReference.Properties")!;
        Assert.IsNotNull(entity1Props.Elements(NsX + "Null").SingleOrDefault(e => (string?)e.Attribute(NsX + "Key") == "RelationshipName"));
        Assert.IsNotNull(entity1Props.Elements(NsX + "Null").SingleOrDefault(e => (string?)e.Attribute(NsX + "Key") == "AttributeName"));
        Assert.AreEqual("False", ReadKey(workflowChildren[1], "IsClosedLoop"));

        var stageNodes = xamlDoc.Descendants(NsMxswa + "ActivityReference")
            .Where(e => ((string?)e.Attribute("AssemblyQualifiedName"))?.Contains("StageComposite", StringComparison.Ordinal) == true)
            .ToList();
        Assert.HasCount(2, stageNodes);

        var stage1Id = ReadKey(stageNodes[0], "StageId");
        var stage2Id = ReadKey(stageNodes[1], "StageId");
        Assert.IsTrue(Guid.TryParse(stage1Id, out _));
        Assert.IsTrue(Guid.TryParse(stage2Id, out _));
        Assert.AreEqual(stage2Id, ReadKey(stageNodes[0], "NextStageId"));
        // Final stage MUST use <x:Null x:Key="NextStageId" />, not empty string
        var stage2Props = stageNodes[1].Element(NsMxswa + "ActivityReference.Properties")!;
        Assert.IsNotNull(stage2Props.Elements(NsX + "Null").SingleOrDefault(e => (string?)e.Attribute(NsX + "Key") == "NextStageId"));
        Assert.AreEqual("0", ReadKey(stageNodes[0], "StageCategory"));
        Assert.AreEqual("3", ReadKey(stageNodes[1], "StageCategory"));

        // Steps MUST use <Sequence DisplayName="ControlStepN"><mcwb:Control ...><mcwb:Control.Parameters>...</mcwb:Control.Parameters></mcwb:Control></Sequence>
        var sequences = xamlDoc.Descendants(NsDefault + "Sequence").ToList();
        Assert.HasCount(3, sequences);
        Assert.AreEqual("ControlStep1", sequences[0].Attribute("DisplayName")!.Value);
        Assert.AreEqual("ControlStep2", sequences[1].Attribute("DisplayName")!.Value);
        Assert.AreEqual("ControlStep3", sequences[2].Attribute("DisplayName")!.Value);

        var controls = sequences.Select(s => s.Element(NsMcwb + "Control")!).ToList();
        Assert.AreEqual("4273EDBD-AC1D-40d3-9FB2-095C621B552D", controls[0].Attribute("ClassId")!.Value);
        Assert.AreEqual("533B9E00-756B-4312-95A0-DC888637AC78", controls[1].Attribute("ClassId")!.Value);
        Assert.AreEqual("67FAC785-CD58-4F9F-ABB3-4B7DDC6ED5ED", controls[2].Attribute("ClassId")!.Value);
        Assert.IsNotNull(controls[0].Element(NsMcwb + "Control.Parameters")?.Element(NsDefault + "InArgument")?.Element(NsDefault + "Literal"));
        Assert.IsTrue(xamlDoc.Descendants(NsMcwo + "StepLabel").Any());

        // Verify clientdata parity + WorkflowStep root + nextStepIndex + round-trip via BpfGraphOperations.ParseClientData
        using var cdDoc = JsonDocument.Parse(compiled.ClientData!);
        var root = cdDoc.RootElement;
        Assert.AreEqual("WorkflowStep:#Microsoft.Crm.Workflow.ObjectModel", root.GetProperty("__class").GetString());
        Assert.AreEqual("4", root.GetProperty("nextStepIndex").GetString()); // 3 steps -> nextStepIndex = "4"

        var parsed = BpfGraphOperations.ParseClientData(compiled.ClientData);
        Assert.HasCount(2, parsed.Stages);
        Assert.AreEqual(stage1Id, parsed.Stages[0].StageId);
        Assert.AreEqual(stage2Id, parsed.Stages[1].StageId);
        Assert.AreEqual(stage2Id, parsed.Stages[0].NextStageId);
        Assert.HasCount(2, parsed.Stages[0].Steps);
        Assert.AreEqual("abiz_name", parsed.Stages[0].Steps[0].AttributeName);
        Assert.IsTrue(parsed.Stages[0].Steps[0].IsRequired);
        Assert.AreEqual("abiz_amount", parsed.Stages[0].Steps[1].AttributeName);
        Assert.HasCount(1, parsed.Stages[1].Steps);
        Assert.AreEqual("abiz_approved", parsed.Stages[1].Steps[0].AttributeName);
    }

    [TestMethod]
    public async Task UpdateDefinition_WithStructuredDefinition_PreservesXClassStageIdsAndProcessStepIds_AndAutoReactivates()
    {
        var bpfId = Guid.NewGuid();
        using var fake = CreateMetadataFake("abiz_document",
            new StringAttributeMetadata { LogicalName = "abiz_name", Format = StringFormat.Text },
            new StringAttributeMetadata { LogicalName = "abiz_debug_context", Format = StringFormat.Text });

        // First compile an initial definition to serve as the existing Active BPF in Dataverse
        var initialDef = """
            {
              "primary_entity": "abiz_document",
              "stages": [
                {
                  "stage_name": "Draft",
                  "stage_category": "Qualify",
                  "steps": [
                    { "attributeName": "abiz_name", "displayName": "Name", "isRequired": true }
                  ]
                }
              ]
            }
            """;
        var initial = BpfDefinitionCompiler.Compile(fake.Client, initialDef, "abiz_document");
        Assert.IsTrue(initial.IsSuccess);

        var initialXamlDoc = XDocument.Parse(initial.Xaml!);
        var originalXClass = initialXamlDoc.Root!.Attribute(NsX + "Class")!.Value;
        var originalStageId = ReadKey(initialXamlDoc.Descendants(NsMxswa + "ActivityReference")
            .Single(e => ((string?)e.Attribute("AssemblyQualifiedName"))?.Contains("StageComposite", StringComparison.Ordinal) == true), "StageId");
        var originalStepId = ReadKey(initialXamlDoc.Descendants(NsMxswa + "ActivityReference")
            .Single(e => ((string?)e.Attribute("AssemblyQualifiedName"))?.Contains("StepComposite", StringComparison.Ordinal) == true), "ProcessStepId");

        UpdateRequest? capturedUpdate = null;
        var setStateHistory = new List<int>();
        var baseExecute = fake.OnExecute!;
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            RowVersion = "99",
            ["name"] = "Doc Approval BPF",
            ["uniquename"] = "abiz_docapproval",
            ["primaryentity"] = "abiz_document",
            ["category"] = new OptionSetValue(4),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(1),
            ["statuscode"] = new OptionSetValue(2),
            ["xaml"] = initial.Xaml,
            ["clientdata"] = initial.ClientData
        };
        fake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest) return baseExecute(req);
            if (req is SetStateRequest setState)
            {
                setStateHistory.Add(setState.State.Value);
                return new SetStateResponse();
            }
            if (req is UpdateRequest upd)
            {
                capturedUpdate = upd;
                return new UpdateResponse();
            }
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        using var conn = CreateBundle(fake);
        var updatePayload = McpPayload.From(new JsonObject
        {
            ["definition"] = JsonNode.Parse("""
                {
                  "primary_entity": "abiz_document",
                  "stages": [
                    {
                      "stage_name": "Draft",
                      "stage_category": "Qualify",
                      "steps": [
                        { "attributeName": "abiz_name", "displayName": "Name", "isRequired": true },
                        { "attributeName": "abiz_debug_context", "displayName": "Debug Context", "isRequired": false }
                      ]
                    }
                  ]
                }
                """)
        });

        var result = await BpfAuthoringOperations.RunAsync(
            conn, "update_definition", bpfId.ToString("D"), null, null, null, updatePayload, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        CollectionAssert.AreEqual(new[] { 0, 1 }, setStateHistory);
        Assert.IsNotNull(capturedUpdate);

        var updatedXaml = capturedUpdate!.Target.GetAttributeValue<string>("xaml");
        var updatedClientData = capturedUpdate.Target.GetAttributeValue<string>("clientdata");
        Assert.IsFalse(string.IsNullOrWhiteSpace(updatedXaml));
        Assert.IsFalse(string.IsNullOrWhiteSpace(updatedClientData));

        var updatedDoc = XDocument.Parse(updatedXaml);
        Assert.AreEqual(originalXClass, updatedDoc.Root!.Attribute(NsX + "Class")!.Value);

        var updatedStageNode = updatedDoc.Descendants(NsMxswa + "ActivityReference")
            .Single(e => ((string?)e.Attribute("AssemblyQualifiedName"))?.Contains("StageComposite", StringComparison.Ordinal) == true);
        Assert.AreEqual(originalStageId, ReadKey(updatedStageNode, "StageId"));

        var updatedStepNodes = updatedDoc.Descendants(NsMxswa + "ActivityReference")
            .Where(e => ((string?)e.Attribute("AssemblyQualifiedName"))?.Contains("StepComposite", StringComparison.Ordinal) == true)
            .ToList();
        Assert.HasCount(2, updatedStepNodes);
        Assert.AreEqual(originalStepId, ReadKey(updatedStepNodes[0], "ProcessStepId"));
        Assert.AreNotEqual(originalStepId, ReadKey(updatedStepNodes[1], "ProcessStepId"));

        // Verify compact response (no echoed xaml or clientdata)
        var data = result.StructuredContent!.Value;
        Assert.AreEqual("updated_active", data.GetProperty("status").GetString());
        Assert.IsTrue(data.GetProperty("wasActive").GetBoolean());
        Assert.IsTrue(data.GetProperty("reactivated").GetBoolean());
        Assert.AreEqual("active", data.GetProperty("currentState").GetString());
        Assert.AreEqual(1, data.GetProperty("stageCount").GetInt32());
        Assert.AreEqual(2, data.GetProperty("stepCount").GetInt32());
        Assert.IsFalse(data.TryGetProperty("xaml", out _));
        Assert.IsFalse(data.TryGetProperty("clientdata", out _));
    }

    [TestMethod]
    public async Task CreateAndUpdateDefinition_MutuallyExclusiveDefinitionAndRawXaml_ReturnsErrorWithZeroWrites()
    {
        var writes = 0;
        using var fake = new FakeSdkClient
        {
            OnCreate = _ => { writes++; return Guid.NewGuid(); },
            OnExecute = _ => { writes++; return new UpdateResponse(); }
        };
        using var conn = CreateBundle(fake);

        var mixedPayload = McpPayload.From(new JsonObject
        {
            ["definition"] = new JsonObject { ["primary_entity"] = "account", ["stages"] = new JsonArray() },
            ["xaml"] = "<Activity />",
            ["uniquename"] = "con_mixedbpf"
        });

        var createResult = await BpfAuthoringOperations.RunAsync(
            conn, "create_definition", null, "Mixed BPF", "account", null, mixedPayload, CancellationToken.None);
        Assert.IsTrue(createResult.IsError == true);

        var updateResult = await BpfAuthoringOperations.RunAsync(
            conn, "update_definition", Guid.NewGuid().ToString("D"), null, null, null, mixedPayload, CancellationToken.None);
        Assert.IsTrue(updateResult.IsError == true);
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public void Compile_MissingAttributeOnStageEntity_ReturnsClearError()
    {
        using var fake = CreateMetadataFake("abiz_document",
            new StringAttributeMetadata { LogicalName = "abiz_name", Format = StringFormat.Text });

        var defJson = """
            {
              "primary_entity": "abiz_document",
              "stages": [
                {
                  "stage_name": "Draft",
                  "steps": [
                    { "attributeName": "abiz_missing_col" }
                  ]
                }
              ]
            }
            """;

        var compiled = BpfDefinitionCompiler.Compile(fake.Client, defJson, "abiz_document");
        Assert.IsFalse(compiled.IsSuccess);
        StringAssert.Contains(compiled.Error!, "abiz_missing_col");
        StringAssert.Contains(compiled.Error!, "abiz_document");
    }

    private static string? ReadKey(XElement activityRef, string key) =>
        activityRef.Element(NsMxswa + "ActivityReference.Properties")?
            .Elements()
            .FirstOrDefault(e => string.Equals((string?)e.Attribute(NsX + "Key"), key, StringComparison.Ordinal))
            ?.Value;

    private static FakeSdkClient CreateMetadataFake(string entityLogicalName, params AttributeMetadata[] attributes)
    {
        var fake = new FakeSdkClient
        {
            OnExecute = req =>
            {
                if (req is RetrieveEntityRequest retrieve &&
                    string.Equals(retrieve.LogicalName, entityLogicalName, StringComparison.OrdinalIgnoreCase))
                {
                    var meta = new EntityMetadata { LogicalName = entityLogicalName };
                    typeof(EntityMetadata)
                        .GetProperty(nameof(EntityMetadata.Attributes), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                        .SetValue(meta, attributes);
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = meta;
                    return resp;
                }
                throw new InvalidOperationException($"Unexpected SDK request: {req.GetType().Name}");
            }
        };
        return fake;
    }
}
