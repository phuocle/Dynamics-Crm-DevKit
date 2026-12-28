#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder.Metadata;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Reflection;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave21ZeroHitMethodsTests
{
    [TestMethod]
    public void ConnectionTypeMetadata_AllZeroHitTypes_ExposeCompleteFields()
    {
        var metas = new IConnectionTypeMetadata[]
        {
            new WorkloadIdentityTypeMetadata(),
            new ManagedIdentityTypeMetadata(),
            new DefaultAzureTypeMetadata()
        };

        foreach (var meta in metas)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(meta.Type));
            Assert.IsFalse(string.IsNullOrWhiteSpace(meta.DisplayName));
            Assert.IsFalse(string.IsNullOrWhiteSpace(meta.Description));
            Assert.IsTrue(meta.Fields.Count > 0);
            foreach (var f in meta.Fields)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(f.FieldName));
                Assert.IsFalse(string.IsNullOrWhiteSpace(f.Label));
            }
        }
    }

    [TestMethod]
    public void RecordQueueAndAccessTeam_StaticPayloadKeyArrays_AreInitialized()
    {
        Assert.IsTrue(RecordQueueAndAccessTeamOperations.AddToQueuePayloadKeys.Length > 0);
        Assert.IsTrue(RecordQueueAndAccessTeamOperations.PickFromQueuePayloadKeys.Length > 0);
        Assert.IsTrue(RecordQueueAndAccessTeamOperations.ReleaseToQueuePayloadKeys.Length > 0);
        Assert.IsTrue(RecordQueueAndAccessTeamOperations.RouteToQueuePayloadKeys.Length > 0);
        Assert.IsTrue(RecordQueueAndAccessTeamOperations.AddToAccessTeamPayloadKeys.Length > 0);
    }

    [TestMethod]
    public void PcfCommand_And_ToolDocCommand_BuildArgRows_CoversAllOptionalRows()
    {
        var pcf = new PcfCommand();
        var pcfMethod = typeof(PcfCommand).GetMethod("BuildArgRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var pcfRows = (System.Collections.Generic.List<string[]>)pcfMethod.Invoke(pcf, [new PcfCommandSettings
        {
            ActionArgument = "deploy",
            Project = "proj",
            Configuration = "Release",
            Solution = "sol",
            Output = "out",
            Environment = "https://org.crm.dynamics.com",
            PushDev = true,
            Control = "new_ctrl",
            DryRun = true
        }])!;
        Assert.IsTrue(pcfRows.Count >= 9);

        var doc = new ToolDocCommand();
        var docMethod = typeof(ToolDocCommand).GetMethod("BuildArgRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var docRows = (System.Collections.Generic.List<string[]>)docMethod.Invoke(doc, [new ToolDocCommandArgs
        {
            Solutions = "SolA",
            Output = "docs",
            TimeZone = "UTC",
            WikiFormat = "github",
            CodeFolders = "src",
            DevOps = "proj",
            Org = "org",
            Project = "p"
        }])!;
        Assert.IsTrue(docRows.Count >= 8);
    }
}
