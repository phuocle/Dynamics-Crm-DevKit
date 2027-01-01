#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;
using DynamicsCrm.DevKit.Cli.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Commands;

[TestClass]
public sealed class Wave14PureCoverageTests
{
    private string _dir = "";

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "devkit-authcert-cov-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    [TestMethod]
    public async Task AuthCertCommand_ValidateGenerateAndExecuteAsync_CoversAllBranches()
    {
        Assert.IsNotNull(AuthCertCommand.Validate(null!));
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "" }));
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "bad/name*" }));
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "ok", Years = 0 }));
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "ok", Years = 20 }));
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "ok", Years = 2, KeySize = 1024 }));
        Assert.IsNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "ok", Years = 2, KeySize = 2048 }));

        // Valid ExecuteAsync
        var cmd = new AuthCertCommand();
        var args = new AuthCertCommandArgs
        {
            Name = "devkit-unit-cert",
            OutputDirectory = _dir,
            Years = 1,
            KeySize = 2048,
            Password = "TestPassword123!"
        };
        var code = await cmd.ExecuteAsync(null!, args, CancellationToken.None);
        Assert.AreEqual(ExitCodes.Success, code);
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "devkit-unit-cert.cer")));
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "devkit-unit-cert.pfx")));

        // Re-running without Force fails with RuntimeError (file exists)
        var codeDup = await cmd.ExecuteAsync(null!, args, CancellationToken.None);
        Assert.AreEqual(ExitCodes.RuntimeError, codeDup);

        // Re-running with Force succeeds
        args.Force = true;
        args.Password = null;
        var codeForce = await cmd.ExecuteAsync(null!, args, CancellationToken.None);
        Assert.AreEqual(ExitCodes.Success, codeForce);

        // Validation error path
        var codeVal = await cmd.ExecuteAsync(null!, new AuthCertCommandArgs { Name = "" }, CancellationToken.None);
        Assert.AreEqual(ExitCodes.ValidationError, codeVal);
    }

    [TestMethod]
    public void RollupColumnDefinition_Parse_CoversStringErrorsAndAllProperties()
    {
        RollupColumnDefinition.Parse(null, out var e1);
        Assert.IsTrue(e1.Count > 0);

        RollupColumnDefinition.Parse(JsonValue.Create("   "), out var e2);
        Assert.IsTrue(e2.Count > 0);

        RollupColumnDefinition.Parse(JsonValue.Create("{bad json"), out var e3);
        Assert.IsTrue(e3.Count > 0);

        RollupColumnDefinition.Parse(JsonNode.Parse("[]"), out var e4);
        Assert.IsTrue(e4.Count > 0);

        var bad = JsonNode.Parse("""
            {
                "unknown_prop": 1,
                "use_hierarchy": "not-bool",
                "hierarchy_relationship": 123,
                "related_entity": 456,
                "relationship": 789
            }
            """);
        RollupColumnDefinition.Parse(bad, out var e5);
        Assert.IsTrue(e5.Count >= 5);

        var goodJson = JsonValue.Create("""
            {
                "use_hierarchy": true,
                "hierarchy_relationship": "account_parent_account",
                "related_entity": "opportunity",
                "relationship": "opportunity_parent_account",
                "source_filter": {
                    "operator": "and",
                    "conditions": [
                        { "field": "statecode", "operator": "eq", "value": 0 }
                    ]
                },
                "related_filter": {
                    "operator": "or",
                    "conditions": [
                        { "field": "estimatedvalue", "operator": "gt", "value": 100 }
                    ]
                },
                "aggregate": {
                    "function": "sum",
                    "field": "estimatedvalue"
                }
            }
            """);
        var def = RollupColumnDefinition.Parse(goodJson, out var e6);
        Assert.IsNotNull(def);
        Assert.IsTrue(def.UseHierarchy);
        Assert.AreEqual("account_parent_account", def.HierarchyRelationship);
        Assert.AreEqual("opportunity", def.RelatedEntity);
    }
}
