using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageEnvironmentVariable;

/// <summary>
/// manage_environment_variable rare-branch coverage on a FakeSdkClient:
/// exception paths, derived schema-name collisions during create, ambiguous
/// schema-name matches, and detail retrieval.
/// </summary>
[TestClass]
public sealed class ManageEnvironmentVariableErrorPathCoverageTests
{
    private FakeSdkClient _fake = null!;
    private readonly List<Entity> _definitions = new();
    private readonly List<Entity> _values = new();
    private readonly List<Entity> _solutions = new();
    private bool _failRetrieveMultiple;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _definitions.Clear();
        _values.Clear();
        _solutions.Clear();
        _failRetrieveMultiple = false;
        _fake.OnRetrieveMultiple = query =>
        {
            if (_failRetrieveMultiple) throw new InvalidOperationException("env var fetch blew up");
            if (query is QueryExpression qe)
            {
                return qe.EntityName switch
                {
                    "environmentvariabledefinition" => new EntityCollection(_definitions),
                    "environmentvariablevalue" => new EntityCollection(_values),
                    "solution" => new EntityCollection(_solutions),
                    _ => new EntityCollection()
                };
            }
            return new EntityCollection();
        };
        _fake.OnRetrieve = (_, _, _) => new Entity("publisher", Guid.NewGuid())
        {
            ["customizationprefix"] = "dev",
            ["customizationoptionvalueprefix"] = 10000
        };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private ManageEnvironmentVariableTool NewTool(bool dryRun = false) =>
        new(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, DryRunTestHelpers.NormalContext());

    private void SeedSolution()
    {
        _solutions.Add(new Entity("solution", Guid.NewGuid())
        {
            ["friendlyname"] = "My Solution",
            ["uniquename"] = "all_env_solution",
            ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
        });
    }

    private static Entity MakeDefinition(string schemaName, string displayName)
    {
        var id = Guid.NewGuid();
        return new Entity("environmentvariabledefinition", id)
        {
            ["environmentvariabledefinitionid"] = id,
            ["schemaname"] = schemaName,
            ["displayname"] = displayName,
            ["type"] = new OptionSetValue(100000000), // string
            ["defaultvalue"] = "default"
        };
    }

    [TestMethod]
    public async Task List_ServiceThrows_ReturnsFriendlyError()
    {
        _failRetrieveMultiple = true;

        var result = NewTool().manage_environment_variable(action: "list");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "env var fetch blew up");
    }

    [TestMethod]
    public async Task Create_DerivedSchemaNameAlreadyExists_ReturnsUpdateHint()
    {
        SeedSolution();
        _definitions.Add(MakeDefinition("dev_NewLabel", "Other Label"));

        var result = NewTool().manage_environment_variable(action: "create",
            display_name: "New Label", type: "string", solution_name: "My Solution");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Environment variable 'dev_NewLabel' resolves to existing environment variable 'dev_NewLabel'");
        StringAssert.Contains(result.GetText(), "Use action='update' to modify it.");
    }

    [TestMethod]
    public async Task Create_DerivedSchemaNameAmbiguous_ReturnsListHint()
    {
        SeedSolution();
        _definitions.Add(MakeDefinition("dev_NewLabelA", "Other Label A"));
        _definitions.Add(MakeDefinition("dev_NewLabelB", "Other Label B"));

        var result = NewTool().manage_environment_variable(action: "create",
            display_name: "New Label", type: "string", solution_name: "My Solution");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Multiple candidates match 'dev_NewLabel'");
        StringAssert.Contains(result.GetText(), "Use manage_admin(resource='env_var', action='list') to see all environment variables.");
    }

    [TestMethod]
    public async Task Detail_BySchemaName_ReturnsDefinitionWithCurrentValue()
    {
        var def = MakeDefinition("dev_var", "Demo Var");
        _definitions.Add(def);
        _values.Add(new Entity("environmentvariablevalue", Guid.NewGuid())
        {
            ["value"] = "current-value",
            ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", def.Id)
        });

        var result = NewTool().manage_environment_variable(action: "detail", variable_name: "dev_var");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Environment variable 'dev_var'");
        var json = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual("current-value", json.GetProperty("currentValue").GetString());
        Assert.AreEqual("default", json.GetProperty("defaultValue").GetString());
    }

    [TestMethod]
    public async Task UndoClear_RestoresValueAndUndoDeleteDryRunPreviewsRecreation()
    {
        var definition = MakeDefinition("dev_api_url", "API URL");
        _definitions.Add(definition);
        var created = new List<Entity>();
        _fake.OnCreate = entity =>
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            created.Add(entity);
            return entity.Id;
        };

        var clearBackup = Path.Combine(Path.GetTempPath(), $"devkit-clear-undo-{Guid.NewGuid():N}.envvar.json");
        var deleteBackup = Path.Combine(Path.GetTempPath(), $"devkit-delete-undo-{Guid.NewGuid():N}.envvar.json");
        try
        {
            File.WriteAllText(clearBackup, TestBackupEnvelopeHelper.Wrap("env_var", new
            {
                action = "clear",
                definitionId = definition.Id,
                valueId = Guid.NewGuid(),
                schemaName = "dev_api_url",
                displayName = "API URL",
                type = "String",
                defaultValue = "default",
                currentValue = "restored"
            }, action: "clear", tool: "manage_admin"));

            var clearUndo = await NewTool().manage_environment_variable_async("undo", backup_path: clearBackup);
            Assert.IsFalse(clearUndo.IsError == true, clearUndo.GetText());
            var restoredValue = created.Single();
            Assert.AreEqual("environmentvariablevalue", restoredValue.LogicalName);
            Assert.AreEqual(definition.Id, restoredValue.GetAttributeValue<EntityReference>("environmentvariabledefinitionid").Id);
            Assert.AreEqual("restored", restoredValue.GetAttributeValue<string>("value"));

            File.WriteAllText(deleteBackup, TestBackupEnvelopeHelper.Wrap("env_var", new
            {
                action = "delete",
                definitionId = Guid.NewGuid(),
                schemaName = "dev_recreated",
                displayName = "Recreated",
                type = "Secret"
            }, action: "delete", tool: "manage_admin"));

            var preview = await NewTool(dryRun: true).manage_environment_variable_async("undo", backup_path: deleteBackup);
            Assert.IsFalse(preview.IsError == true, preview.GetText());
            StringAssert.Contains(preview.GetText(), "Would UNDO delete");
            StringAssert.Contains(preview.GetText(), "Secret values were masked");
            Assert.AreEqual(1, created.Count, "Dry-run undo must not recreate a definition or value.");
        }
        finally
        {
            if (File.Exists(clearBackup)) File.Delete(clearBackup);
            if (File.Exists(deleteBackup)) File.Delete(deleteBackup);
        }
    }
}
