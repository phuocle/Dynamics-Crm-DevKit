#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Mcp012And013RegressionTests
{
    private string _tempWorkspace = "";

    [TestInitialize]
    public void Initialize()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _tempWorkspace = Path.Combine(Path.GetTempPath(), "devkit-mcp-012-013-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempWorkspace);
    }

    [TestCleanup]
    public void Cleanup()
    {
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

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://union-mcp-test.crm5.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null);
    }

    private static EntityMetadata BuildEntity(string logicalName, AttributeMetadata[] attributes, EntityKeyMetadata[]? keys = null)
    {
        var meta = TestMetadata.Entity(logicalName, logicalName, attributes);
        SetProperty(meta, nameof(EntityMetadata.PrimaryIdAttribute), $"{logicalName}id");
        SetProperty(meta, nameof(EntityMetadata.PrimaryNameAttribute), "abizt_name");
        if (keys != null)
            SetProperty(meta, nameof(EntityMetadata.Keys), keys);
        return meta;
    }

    private static Label MakeLabel(string text) =>
        new(text, 1033) { UserLocalizedLabel = new LocalizedLabel(text, 1033) };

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

    // =========================================================================
    // MCP-012: Summary must reflect actual backup type (option vs formula)
    // =========================================================================

    [TestMethod]
    public async Task Mcp012_DeleteLocalChoiceOptions_SummaryReportsOptionBackup_AndPreservesOrderAndEnvelope()
    {
        using var fake = new FakeSdkClient();
        var colMetadataId = Guid.NewGuid();
        var optionSet = new OptionSetMetadata
        {
            IsGlobal = false,
            Options =
            {
                new OptionMetadata(MakeLabel("Keep"), 101000000),
                new OptionMetadata(MakeLabel("Remove This"), 101000001)
            }
        };
        var picklist = new PicklistAttributeMetadata
        {
            MetadataId = colMetadataId,
            LogicalName = "abizt_delete_local_option",
            SchemaName = "abizt_delete_local_option",
            DisplayName = new Label("Delete Local Option", 1033),
            OptionSet = optionSet
        };
        SetProperty(picklist, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProperty(picklist, nameof(AttributeMetadata.IsManaged), (bool?)false);

        var entityMeta = BuildEntity("abizt_mcp_fixture", [picklist]);
        var order = new List<string>();
        var deletedOptionValues = new List<int>();
        string? backupObservedBeforeDelete = null;

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            RetrieveAttributeRequest => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = picklist } },
            DeleteOptionValueRequest delOpt => HandleDeleteOption(delOpt),
            PublishXmlRequest => HandlePublish(),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);

        OrganizationResponse HandleDeleteOption(DeleteOptionValueRequest req)
        {
            var backupDir = Path.Combine(_tempWorkspace, ".devkit", "default", "column", "abizt_mcp_fixture");
            if (Directory.Exists(backupDir))
                backupObservedBeforeDelete = Directory.GetFiles(backupDir, "*-delete-options.column.json").FirstOrDefault();
            order.Add("delete_option");
            deletedOptionValues.Add(req.Value);
            var toRemove = optionSet.Options.FirstOrDefault(o => o.Value == req.Value);
            if (toRemove != null) optionSet.Options.Remove(toRemove);
            return new DeleteOptionValueResponse();
        }

        OrganizationResponse HandlePublish()
        {
            order.Add("publish");
            return new PublishXmlResponse();
        }

        var tool = new ManageColumnTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null)
        {
            _envFolder = "default",
            _environmentHost = "union-mcp-test.crm5.dynamics.com",
            _workspaceFolder = _tempWorkspace,
            AskUser = (_, _) =>
            {
                order.Add("confirm");
                return Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        ["confirmDeleteColumnOptions"] = JsonDocument.Parse("true").RootElement
                    }
                });
            }
        };

        CallToolResult result;
        using (InteractiveConfirmationContext.Begin())
        {
            result = await tool.manage_column_async(
                entity_name: "abizt_mcp_fixture",
                logical_name: "abizt_delete_local_option",
                delete_options: "[101000001]");
        }

        Assert.IsFalse(result.IsError == true, Text(result));
        CollectionAssert.AreEqual(new[] { "confirm", "delete_option", "publish" }, order);
        Assert.IsNotNull(backupObservedBeforeDelete, "Option backup file must exist before DeleteOptionValueRequest runs.");
        CollectionAssert.AreEqual(new[] { 101000001 }, deletedOptionValues);
        Assert.AreEqual(1, optionSet.Options.Count);
        Assert.AreEqual(101000000, optionSet.Options[0].Value);

        var text = Text(result);
        var structured = result.StructuredContent!.Value;
        var summary = structured.GetProperty("summary").GetString() ?? "";

        StringAssert.Contains(text, "Option backup saved.");
        StringAssert.Contains(summary, "Option backup saved.");
        Assert.IsFalse(text.Contains("Formula backup saved.", StringComparison.OrdinalIgnoreCase), text);
        Assert.IsFalse(summary.Contains("Formula backup saved.", StringComparison.OrdinalIgnoreCase), summary);

        var backupPath = structured.GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
        StringAssert.EndsWith(backupPath!, "-delete-options.column.json");
        Assert.IsTrue(File.Exists(backupPath));

        using var doc = JsonDocument.Parse(File.ReadAllText(backupPath!));
        Assert.AreEqual(2, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.AreEqual("delete_options", doc.RootElement.GetProperty("action").GetString());
        Assert.AreEqual("abizt_mcp_fixture.abizt_delete_local_option", doc.RootElement.GetProperty("objectName").GetString());
        var deletedOptionsJson = doc.RootElement.GetProperty("data").GetProperty("deletedOptions");
        Assert.AreEqual(1, deletedOptionsJson.GetArrayLength());
        Assert.AreEqual(101000001, deletedOptionsJson[0].GetProperty("value").GetInt32());
        Assert.AreEqual("Remove This", deletedOptionsJson[0].GetProperty("label").GetString());
    }

    [TestMethod]
    public async Task Mcp012_FormulaUpdateControl_SummaryStillReportsFormulaBackupSaved()
    {
        using var fake = new FakeSdkClient();
        var colMetadataId = Guid.NewGuid();
        var currentFormula = "=1";
        var formulaCol = new IntegerAttributeMetadata
        {
            MetadataId = colMetadataId,
            LogicalName = "abizt_calc_score",
            SchemaName = "abizt_calc_score",
            DisplayName = new Label("Calc Score", 1033),
            SourceType = 3,
            FormulaDefinition = currentFormula
        };
        SetProperty(formulaCol, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProperty(formulaCol, nameof(AttributeMetadata.IsManaged), (bool?)false);

        var entityMeta = BuildEntity("abizt_mcp_fixture", [formulaCol]);
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            RetrieveAttributeRequest => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = formulaCol } },
            UpdateAttributeRequest upd => HandleUpdateFormula(upd),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);

        OrganizationResponse HandleUpdateFormula(UpdateAttributeRequest upd)
        {
            if (upd.Attribute is IntegerAttributeMetadata updatedInt)
                formulaCol.FormulaDefinition = updatedInt.FormulaDefinition;
            return new UpdateAttributeResponse();
        }

        var tool = new ManageColumnTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null)
        {
            _envFolder = "default",
            _environmentHost = "union-mcp-test.crm5.dynamics.com",
            _workspaceFolder = _tempWorkspace
        };

        var result = await tool.manage_column_async(
            entity_name: "abizt_mcp_fixture",
            logical_name: "abizt_calc_score",
            formula_expression: "=1+1");

        Assert.IsFalse(result.IsError == true, Text(result));
        var text = Text(result);
        var structured = result.StructuredContent!.Value;
        var summary = structured.GetProperty("summary").GetString() ?? "";

        StringAssert.Contains(text, "Formula backup saved.");
        StringAssert.Contains(summary, "Formula backup saved.");
        Assert.IsFalse(text.Contains("Option backup saved.", StringComparison.OrdinalIgnoreCase), text);
        Assert.IsFalse(summary.Contains("Option backup saved.", StringComparison.OrdinalIgnoreCase), summary);

        var backupPath = structured.GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
        StringAssert.EndsWith(backupPath!, "-formula.formula.json");
        Assert.IsTrue(File.Exists(backupPath));
    }

    // =========================================================================
    // MCP-013: Alternate key naming contract (default vs explicit snake_case)
    // =========================================================================

    [TestMethod]
    public async Task Mcp013_KeyCreate_ExplicitSnakeCaseViaSchemaNameOrTopLevelName_DetailReadbackAndDeleteBackup()
    {
        using var fake = new FakeSdkClient();
        var keys = new List<EntityKeyMetadata>();
        var createdKeyId = Guid.NewGuid();
        var deletedNames = new List<string>();

        EntityMetadata CurrentMeta() => BuildEntity(
            "abizt_mcp_target_a",
            [TestMetadata.String("abizt_name", "Name")],
            keys: keys.ToArray());

        var (solRow, pubRow) = MakeSolutionWithPublisher("abiz_mcp_test_solution", "MCP Test Solution", "abizt");
        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "solution")
                return new EntityCollection([solRow]);
            return new EntityCollection();
        };
        fake.OnRetrieve = (entity, id, _) => entity == "publisher" && id == pubRow.Id
            ? pubRow
            : throw new InvalidOperationException($"Unexpected retrieve {entity}");

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { CurrentMeta() } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = CurrentMeta() } },
            CreateEntityKeyRequest createReq => HandleCreateKey(createReq),
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            DeleteEntityKeyRequest delReq => HandleDeleteKey(delReq),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        OrganizationResponse HandleCreateKey(CreateEntityKeyRequest req)
        {
            var id = keys.Count == 0 ? createdKeyId : Guid.NewGuid();
            var labelText = req.EntityKey.DisplayName?.UserLocalizedLabel?.Label
                ?? req.EntityKey.DisplayName?.LocalizedLabels?.FirstOrDefault()?.Label;
            var created = new EntityKeyMetadata
            {
                MetadataId = id,
                SchemaName = req.EntityKey.SchemaName,
                LogicalName = req.EntityKey.SchemaName.ToLowerInvariant(),
                DisplayName = labelText != null ? MakeLabel(labelText) : req.EntityKey.DisplayName,
                KeyAttributes = req.EntityKey.KeyAttributes
            };
            SetProperty(created, nameof(EntityKeyMetadata.IsManaged), (bool?)false);
            SetProperty(created, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
            keys.Add(created);
            return new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = id } };
        }

        OrganizationResponse HandleDeleteKey(DeleteEntityKeyRequest req)
        {
            deletedNames.Add(req.Name);
            keys.RemoveAll(k => string.Equals(k.LogicalName, req.Name, StringComparison.OrdinalIgnoreCase));
            return new DeleteEntityKeyResponse();
        }

        var conn = MakeBundle(fake);

        // 1. Explicit snake_case via payload.schema_name (Union-Hub documented contract)
        var createSnake = await ManageEntityKeyTool.RunAsync(
            conn, "create", "abizt_mcp_target_a", null, "abiz_mcp_test_solution",
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "MCP Fixture Name Key",
                ["schema_name"] = " abizt_mcp_fixture_name_key ",
                ["key_attributes"] = new JsonArray("abizt_name")
            }),
            CancellationToken.None);

        Assert.IsFalse(createSnake.IsError == true, Text(createSnake));
        var createJson = createSnake.StructuredContent!.Value;
        Assert.AreEqual("created", createJson.GetProperty("status").GetString());
        Assert.AreEqual("abizt_mcp_fixture_name_key", createJson.GetProperty("schemaName").GetString());
        Assert.AreEqual("abizt_mcp_fixture_name_key", createJson.GetProperty("logicalName").GetString());
        Assert.AreEqual(createdKeyId.ToString("D"), createJson.GetProperty("entityKeyId").GetString());
        Assert.AreEqual("MCP Fixture Name Key", createJson.GetProperty("displayName").GetString());

        // 2. key/detail reads back identical schemaName, logicalName, metadataId, keyAttributes, displayName, Active
        var detailRes = await ManageEntityKeyTool.RunAsync(
            conn, "detail", "abizt_mcp_target_a", "abizt_mcp_fixture_name_key", null,
            McpPayload.From(null), CancellationToken.None);
        Assert.IsFalse(detailRes.IsError == true, Text(detailRes));
        var keyDetail = detailRes.StructuredContent!.Value.GetProperty("key");
        Assert.AreEqual(createdKeyId.ToString("D"), keyDetail.GetProperty("metadataId").GetString());
        Assert.AreEqual("abizt_mcp_fixture_name_key", keyDetail.GetProperty("schemaName").GetString());
        Assert.AreEqual("abizt_mcp_fixture_name_key", keyDetail.GetProperty("logicalName").GetString());
        Assert.AreEqual("MCP Fixture Name Key", keyDetail.GetProperty("displayName").GetString());
        Assert.AreEqual("Active", keyDetail.GetProperty("indexStatus").GetString());
        CollectionAssert.AreEqual(
            new[] { "abizt_name" },
            keyDetail.GetProperty("keyAttributes").EnumerateArray().Select(e => e.GetString()).ToArray());

        // 3. Explicit snake_case via top-level name parameter (omitting payload.schema_name)
        var createTopLevel = await ManageEntityKeyTool.RunAsync(
            conn, "create", "abizt_mcp_target_a", "abizt_mcp_alt_name_key", "abiz_mcp_test_solution",
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "MCP Alt Name Key",
                ["key_attributes"] = new JsonArray("abizt_name")
            }),
            CancellationToken.None);
        Assert.IsFalse(createTopLevel.IsError == true, Text(createTopLevel));
        Assert.AreEqual("abizt_mcp_alt_name_key", createTopLevel.StructuredContent!.Value.GetProperty("schemaName").GetString());
        Assert.AreEqual("abizt_mcp_alt_name_key", createTopLevel.StructuredContent!.Value.GetProperty("logicalName").GetString());

        // 4. Wrong publisher prefix on explicit schema_name is rejected cleanly when solution_name is provided
        var badPrefix = await ManageEntityKeyTool.RunAsync(
            conn, "create", "abizt_mcp_target_a", null, "abiz_mcp_test_solution",
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "Wrong Prefix Key",
                ["schema_name"] = "wrong_mcp_key",
                ["key_attributes"] = new JsonArray("abizt_name")
            }),
            CancellationToken.None);
        Assert.IsTrue(badPrefix.IsError == true);
        StringAssert.Contains(Text(badPrefix), "must start with the publisher prefix 'abizt_'");

        // 5. Conflicting top-level name and payload.logical_name is rejected cleanly
        var mismatchName = await ManageEntityKeyTool.RunAsync(
            conn, "create", "abizt_mcp_target_a", "abizt_one", "abiz_mcp_test_solution",
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "Mismatch Key",
                ["logical_name"] = "abizt_two",
                ["key_attributes"] = new JsonArray("abizt_name")
            }),
            CancellationToken.None);
        Assert.IsTrue(mismatchName.IsError == true);
        StringAssert.Contains(Text(mismatchName), "does not match payload.logical_name");

        // 6. key/delete keeps Elicitation confirmation and Envelope v2 backup
        var declined = await ManageEntityKeyTool.RunAsync(
            conn, "delete", "abizt_mcp_target_a", "abizt_mcp_fixture_name_key", null,
            McpPayload.From(null), CancellationToken.None,
            (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }),
            () => Task.FromResult(_tempWorkspace));
        Assert.AreEqual("confirmation_declined", declined.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, deletedNames.Count);

        var deleted = await ManageEntityKeyTool.RunAsync(
            conn, "delete", "abizt_mcp_target_a", "abizt_mcp_fixture_name_key", null,
            McpPayload.From(null), CancellationToken.None,
            (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement> { ["confirmDeleteAlternateKey"] = JsonDocument.Parse("true").RootElement }
            }),
            () => Task.FromResult(_tempWorkspace));
        Assert.IsFalse(deleted.IsError == true, Text(deleted));
        CollectionAssert.AreEqual(new[] { "abizt_mcp_fixture_name_key" }, deletedNames);
        var keyBackupPath = deleted.StructuredContent!.Value.GetProperty("backupPath").GetString();
        Assert.IsTrue(!string.IsNullOrWhiteSpace(keyBackupPath) && File.Exists(keyBackupPath));
    }

    [TestMethod]
    public async Task Mcp013_KeyCreate_DefaultDerivationWithoutExplicitName_PreservesPortalCasingContract()
    {
        using var fake = new FakeSdkClient();
        var entityMeta = BuildEntity("abizt_mcp_target_a", [TestMetadata.String("abizt_name", "Name")]);

        var (solRow, pubRow) = MakeSolutionWithPublisher("abiz_mcp_test_solution", "MCP Test Solution", "abizt");
        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "solution")
                return new EntityCollection([solRow]);
            return new EntityCollection();
        };
        fake.OnRetrieve = (entity, id, _) => entity == "publisher" && id == pubRow.Id
            ? pubRow
            : throw new InvalidOperationException($"Unexpected retrieve {entity}");
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
            CreateEntityKeyRequest => new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = Guid.NewGuid() } },
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var result = await ManageEntityKeyTool.RunAsync(
            MakeBundle(fake), "create", "abizt_mcp_target_a", null, "abiz_mcp_test_solution",
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "MCP Fixture Name Key",
                ["key_attributes"] = new JsonArray("abizt_name")
            }),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("abizt_MCPFixtureNameKey", result.StructuredContent!.Value.GetProperty("schemaName").GetString());
        Assert.AreEqual("abizt_mcpfixturenamekey", result.StructuredContent!.Value.GetProperty("logicalName").GetString());
    }

    [TestMethod]
    public void Mcp013_SchemaToolsGuide_DocumentsSnakeCaseKeyCreateContract()
    {
        var asm = typeof(ManageSchemaTool).Assembly;
        const string resourceName = "DynamicsCrm.DevKit.Cli.Mcp.Resources.Instructions.schema_tools_guide.md";
        using var stream = asm.GetManifestResourceStream(resourceName);
        Assert.IsNotNull(stream, $"Embedded guide resource '{resourceName}' not found.");
        using var reader = new StreamReader(stream);
        var markdown = reader.ReadToEnd();

        StringAssert.Contains(markdown, "### Naming contract (`action='create'`)");
        StringAssert.Contains(markdown, "\"schema_name\":\"abizt_mcp_fixture_name_key\"");
        StringAssert.Contains(markdown, "abizt_MCPFixtureNameKey");
        StringAssert.Contains(markdown, "\"action\":\"detail\"");
    }
}
