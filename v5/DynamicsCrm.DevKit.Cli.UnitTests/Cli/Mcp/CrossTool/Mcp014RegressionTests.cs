#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Mcp014RegressionTests
{
    private string _tempWorkspace = "";

    [TestInitialize]
    public void Initialize()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _tempWorkspace = Path.Combine(Path.GetTempPath(), "devkit-mcp-014-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempWorkspace);
    }

    [TestCleanup]
    public void Cleanup()
    {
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

    private static EntityMetadata BuildEntity(string logicalName, List<AttributeMetadata> attributes)
    {
        var meta = TestMetadata.Entity(logicalName, logicalName, attributes.ToArray());
        SetProperty(meta, nameof(EntityMetadata.PrimaryIdAttribute), $"{logicalName}id");
        SetProperty(meta, nameof(EntityMetadata.PrimaryNameAttribute), "abizt_name");
        return meta;
    }

    private static (Entity Solution, Entity Publisher) MakeSolutionWithPublisher(string uniqueName, string friendlyName, string prefix)
    {
        var pubId = Guid.NewGuid();
        var pub = new Entity("publisher", pubId)
        {
            ["customizationprefix"] = prefix,
            ["customizationoptionvalueprefix"] = 10100
        };
        var sol = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = uniqueName,
            ["friendlyname"] = friendlyName,
            ["ismanaged"] = false,
            ["publisherid"] = new EntityReference("publisher", pubId)
        };
        return (sol, pub);
    }

    private static IMcpConnectionResolver CreateResolver(FakeSdkClient fake)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://union-mcp-test.crm5.dynamics.com"));
        var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, connInfo, null, null);
        var resolver = A.Fake<IMcpConnectionResolver>();
        A.CallTo(() => resolver.ResolveAsync(A<string?>._, A<CancellationToken>._)).Returns(Task.FromResult(bundle));
        return resolver;
    }

    private static StringAttributeMetadata CloneStringAttribute(StringAttributeMetadata source, Guid metadataId, int savedMaxLength)
    {
        var saved = new StringAttributeMetadata
        {
            MetadataId = metadataId,
            LogicalName = source.LogicalName,
            SchemaName = source.SchemaName,
            DisplayName = source.DisplayName,
            Description = source.Description,
            MaxLength = savedMaxLength,
            FormatName = source.FormatName ?? StringFormatName.Text,
            RequiredLevel = source.RequiredLevel,
            SourceType = source.SourceType
        };
        if (FormulaColumnSpec.ReadDefinition(source) is { } formulaDef)
            SetProperty(saved, "FormulaDefinition", formulaDef);
        SetProperty(saved, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProperty(saved, nameof(AttributeMetadata.IsManaged), (bool?)false);
        return saved;
    }

    private static FakeSdkClient CreateDataverseFake(
        string entityLogicalName,
        string solutionUniqueName,
        string publisherPrefix,
        List<AttributeMetadata> attributes,
        Func<StringAttributeMetadata, int> savedMaxLengthSelector)
    {
        var fake = new FakeSdkClient();
        var (solRow, pubRow) = MakeSolutionWithPublisher(solutionUniqueName, solutionUniqueName, publisherPrefix);
        var byId = attributes
            .Where(a => a.MetadataId.HasValue)
            .ToDictionary(a => a.MetadataId!.Value, a => a);

        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "solution")
                    return new EntityCollection([solRow]);
                if (qe.EntityName == "organization")
                    return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);
            }
            return new EntityCollection();
        };

        fake.OnRetrieve = (entity, id, _) => entity == "publisher" && id == pubRow.Id
            ? pubRow
            : throw new InvalidOperationException($"Unexpected retrieve {entity}/{id}");

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = new[] { BuildEntity(entityLogicalName, attributes) } }
            },
            RetrieveEntityRequest => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = BuildEntity(entityLogicalName, attributes) }
            },
            CreateAttributeRequest createReq => HandleCreate(createReq),
            UpdateAttributeRequest updateReq => HandleUpdate(updateReq),
            RetrieveAttributeRequest retrieveReq => HandleRetrieve(retrieveReq),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        OrganizationResponse HandleCreate(CreateAttributeRequest createReq)
        {
            var id = Guid.NewGuid();
            AttributeMetadata saved = createReq.Attribute is StringAttributeMetadata str
                ? CloneStringAttribute(str, id, savedMaxLengthSelector(str))
                : createReq.Attribute;
            saved.MetadataId = id;
            attributes.Add(saved);
            byId[id] = saved;
            return new CreateAttributeResponse { Results = { ["AttributeId"] = id } };
        }

        OrganizationResponse HandleUpdate(UpdateAttributeRequest updateReq)
        {
            var existing = attributes.FirstOrDefault(a =>
                string.Equals(a.LogicalName, updateReq.Attribute.LogicalName, StringComparison.OrdinalIgnoreCase));
            if (existing is StringAttributeMetadata existingStr && updateReq.Attribute is StringAttributeMetadata updatedStr)
            {
                if (FormulaColumnSpec.ReadDefinition(updatedStr) is { } updatedFormula)
                    SetProperty(existingStr, "FormulaDefinition", updatedFormula);
            }
            return new UpdateAttributeResponse();
        }

        OrganizationResponse HandleRetrieve(RetrieveAttributeRequest retrieveReq)
        {
            AttributeMetadata? found = null;
            if (retrieveReq.MetadataId != Guid.Empty && byId.TryGetValue(retrieveReq.MetadataId, out var fromId))
                found = fromId;
            else if (!string.IsNullOrWhiteSpace(retrieveReq.LogicalName))
                found = attributes.FirstOrDefault(a =>
                    string.Equals(a.LogicalName, retrieveReq.LogicalName, StringComparison.OrdinalIgnoreCase));

            return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = found } };
        }

        return fake;
    }

    private static TableAttributeEntry ProjectWithGetTables(string entityName, AttributeMetadata attribute)
    {
        var buildAttr = typeof(GetTablesTool).GetMethod("BuildAttribute", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (TableAttributeEntry)buildAttr.Invoke(null, [entityName, attribute, "full"])!;
    }

    [TestMethod]
    public async Task Mcp014_PowerFxStringCreate_WithoutMaxLength_ReportsSavedDataverseMaxLength4000_AndPreservesMcp012FormulaUpdateBackup()
    {
        var attributes = new List<AttributeMetadata> { TestMetadata.String("abizt_name", "Name") };
        using var fake = CreateDataverseFake(
            "abizt_mcp_fixture",
            "abiz_mcp_retest_20261210",
            "abizt",
            attributes,
            str => str.SourceType == 3 ? 4000 : (str.MaxLength ?? 100));

        var router = new ManageSchemaTool(CreateResolver(fake));

        var createResult = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "abizt_mcp_fixture",
            solution_name: "abiz_mcp_retest_20261210",
            payload: JsonNode.Parse("""
                {
                  "display_name": "MCP-012 Formula Backup Test",
                  "schema_name": "abizt_mcp012_formula_test",
                  "attribute_type": "string",
                  "formula_expression": "=\"MCP-012 before\""
                }
                """)!.AsObject(),
            env: "default");

        Assert.IsFalse(createResult.IsError == true, Text(createResult));
        var createdJson = createResult.StructuredContent!.Value;
        Assert.AreEqual("created", createdJson.GetProperty("status").GetString());
        var extra = createdJson.GetProperty("extra");
        Assert.AreEqual("4000", extra.GetProperty("maxLength").GetString());
        Assert.AreEqual("Text", extra.GetProperty("format").GetString());
        Assert.IsFalse(extra.TryGetProperty("requestedMaxLength", out _), "Omitted max_length should not emit requestedMaxLength.");
        Assert.IsFalse(createdJson.TryGetProperty("warnings", out _), "Omitted max_length on Power Fx create should not emit warnings.");

        // Inspect metadata matches create response maxLength
        var savedAttr = attributes.OfType<StringAttributeMetadata>().Single(a => a.LogicalName == "abizt_mcp012_formula_test");
        var inspectedBefore = ProjectWithGetTables("abizt_mcp_fixture", savedAttr);
        Assert.AreEqual(4000, inspectedBefore.MaxLength);

        // MCP-012 continuity: formula update still saves Formula backup and keeps maxLength=4000
        var worker = new ManageColumnTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null)
        {
            _envFolder = "default",
            _environmentHost = "union-mcp-test.crm5.dynamics.com",
            _workspaceFolder = _tempWorkspace
        };
        var updateResult = await worker.manage_column_async(
            entity_name: "abizt_mcp_fixture",
            logical_name: "abizt_mcp012_formula_test",
            formula_expression: "=\"MCP-012 after\"");

        Assert.IsFalse(updateResult.IsError == true, Text(updateResult));
        var updateJson = updateResult.StructuredContent!.Value;
        StringAssert.Contains(updateJson.GetProperty("summary").GetString() ?? "", "Formula backup saved.");
        var backupPath = updateJson.GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
        StringAssert.EndsWith(backupPath!, "-formula.formula.json");
        Assert.IsTrue(File.Exists(backupPath));

        var inspectedAfter = ProjectWithGetTables("abizt_mcp_fixture", savedAttr);
        Assert.AreEqual(4000, inspectedAfter.MaxLength);
    }

    [TestMethod]
    public async Task Mcp014_PowerFxStringCreate_WithExplicitMaxLengthOverriddenByDataverse_ReportsSavedAndRequestedMaxLengthWithWarning()
    {
        var attributes = new List<AttributeMetadata> { TestMetadata.String("abizt_name", "Name") };
        using var fake = CreateDataverseFake(
            "abizt_mcp_fixture",
            "abiz_mcp_retest_20261210",
            "abizt",
            attributes,
            str => str.SourceType == 3 ? 4000 : (str.MaxLength ?? 100));

        var router = new ManageSchemaTool(CreateResolver(fake));

        var createResult = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "abizt_mcp_fixture",
            solution_name: "abiz_mcp_retest_20261210",
            payload: JsonNode.Parse("""
                {
                  "display_name": "MCP-014 Explicit Length Formula",
                  "schema_name": "abizt_mcp014_explicit_len",
                  "attribute_type": "string",
                  "max_length": 250,
                  "formula_expression": "=\"hello\""
                }
                """)!.AsObject(),
            env: "default");

        Assert.IsFalse(createResult.IsError == true, Text(createResult));
        var createdJson = createResult.StructuredContent!.Value;
        var extra = createdJson.GetProperty("extra");
        Assert.AreEqual("4000", extra.GetProperty("maxLength").GetString());
        Assert.AreEqual("250", extra.GetProperty("requestedMaxLength").GetString());
        Assert.IsTrue(createdJson.TryGetProperty("warnings", out var warnings));
        Assert.AreEqual(1, warnings.GetArrayLength());
        StringAssert.Contains(warnings[0].GetString()!, "Requested max_length=250");
        StringAssert.Contains(warnings[0].GetString()!, "saved maxLength=4000");
    }

    [TestMethod]
    public async Task Mcp014_PlainStringCreate_DefaultAndExplicitMaxLength_PreservesExistingReporting()
    {
        var attributes = new List<AttributeMetadata> { TestMetadata.String("abizt_name", "Name") };
        using var fake = CreateDataverseFake(
            "abizt_mcp_fixture",
            "abiz_mcp_retest_20261210",
            "abizt",
            attributes,
            str => str.SourceType == 3 ? 4000 : (str.MaxLength ?? 100));

        var router = new ManageSchemaTool(CreateResolver(fake));

        // 1. Default text column (no max_length) -> still reports maxLength="100", no warning
        var defaultText = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "abizt_mcp_fixture",
            solution_name: "abiz_mcp_retest_20261210",
            payload: JsonNode.Parse("""
                {
                  "display_name": "Plain Default Text",
                  "schema_name": "abizt_plain_default",
                  "attribute_type": "string"
                }
                """)!.AsObject(),
            env: "default");

        Assert.IsFalse(defaultText.IsError == true, Text(defaultText));
        var defaultJson = defaultText.StructuredContent!.Value;
        Assert.AreEqual("100", defaultJson.GetProperty("extra").GetProperty("maxLength").GetString());
        Assert.IsFalse(defaultJson.GetProperty("extra").TryGetProperty("requestedMaxLength", out _));
        Assert.IsFalse(defaultJson.TryGetProperty("warnings", out _));

        // 2. Explicit text column (max_length=250) -> reports maxLength="250", no warning
        var explicitText = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "abizt_mcp_fixture",
            solution_name: "abiz_mcp_retest_20261210",
            payload: JsonNode.Parse("""
                {
                  "display_name": "Plain Explicit Text",
                  "schema_name": "abizt_plain_explicit",
                  "attribute_type": "string",
                  "max_length": 250
                }
                """)!.AsObject(),
            env: "default");

        Assert.IsFalse(explicitText.IsError == true, Text(explicitText));
        var explicitJson = explicitText.StructuredContent!.Value;
        Assert.AreEqual("250", explicitJson.GetProperty("extra").GetProperty("maxLength").GetString());
        Assert.IsFalse(explicitJson.GetProperty("extra").TryGetProperty("requestedMaxLength", out _));
        Assert.IsFalse(explicitJson.TryGetProperty("warnings", out _));
    }

    [TestMethod]
    public async Task Mcp014_PowerFxStringCreate_EmptyAndCloned_ReportSavedDataverseMaxLength4000()
    {
        var sourceFx = new StringAttributeMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "abizt_source_fx",
            SchemaName = "abizt_source_fx",
            DisplayName = new Label("Source Fx", 1033),
            MaxLength = 4000,
            FormatName = StringFormatName.Text,
            SourceType = 3
        };
        SetProperty(sourceFx, "FormulaDefinition", "\"source\"");
        SetProperty(sourceFx, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProperty(sourceFx, nameof(AttributeMetadata.IsManaged), (bool?)false);

        var attributes = new List<AttributeMetadata> { TestMetadata.String("abizt_name", "Name"), sourceFx };
        using var fake = CreateDataverseFake(
            "abizt_mcp_fixture",
            "abiz_mcp_retest_20261210",
            "abizt",
            attributes,
            str => str.SourceType == 3 ? 4000 : (str.MaxLength ?? 100));

        var router = new ManageSchemaTool(CreateResolver(fake));

        var fxResult = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "abizt_mcp_fixture",
            solution_name: "abiz_mcp_retest_20261210",
            payload: JsonNode.Parse("""
                {
                  "display_name": "Fx String",
                  "schema_name": "abizt_fx_str",
                  "attribute_type": "string",
                  "formula_expression": "\"source\""
                }
                """)!.AsObject(),
            env: "default");

        Assert.IsFalse(fxResult.IsError == true, Text(fxResult));
        var fxJson = fxResult.StructuredContent!.Value;
        Assert.AreEqual("4000", fxJson.GetProperty("extra").GetProperty("maxLength").GetString());
        Assert.IsFalse(fxJson.GetProperty("extra").TryGetProperty("requestedMaxLength", out _));
        Assert.IsFalse(fxJson.TryGetProperty("warnings", out _));

        // Legacy clone/empty-shell keys are rejected after Zero-XAML refactor.
        var legacySourceType = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "abizt_mcp_fixture",
            solution_name: "abiz_mcp_retest_20261210",
            payload: JsonNode.Parse("""
                {
                  "display_name": "Legacy Shell",
                  "schema_name": "abizt_legacy_shell",
                  "attribute_type": "string",
                  "formula_source_type": "powerfx"
                }
                """)!.AsObject(),
            env: "default");
        Assert.IsTrue(legacySourceType.IsError == true);
        StringAssert.Contains(Text(legacySourceType), "formula_source_type");

        var legacyClone = await router.InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "abizt_mcp_fixture",
            solution_name: "abiz_mcp_retest_20261210",
            payload: JsonNode.Parse("""
                {
                  "display_name": "Legacy Clone",
                  "schema_name": "abizt_legacy_clone",
                  "attribute_type": "string",
                  "formula_definition": "abizt_mcp_fixture:abizt_source_fx"
                }
                """)!.AsObject(),
            env: "default");
        Assert.IsTrue(legacyClone.IsError == true);
        StringAssert.Contains(Text(legacyClone), "formula_definition");
    }
}
