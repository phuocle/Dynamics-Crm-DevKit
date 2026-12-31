#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using System;
using System.IO;
using System.Reflection;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave24PureHelpersSweepTests
{
    [TestMethod]
    public void SolutionHistoryInspector_BuildPermissionDeniedError_ReturnsError()
    {
        var mi = typeof(SolutionHistoryInspector).GetMethod("BuildPermissionDeniedError", BindingFlags.Static | BindingFlags.NonPublic)!;
        var res = mi.Invoke(null, [new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220), Message = "Denied" })]);
        Assert.IsNotNull(res);
    }

    [TestMethod]
    public void ImportLogInspector_IsPermissionDenied_CoversAllErrorCodes()
    {
        var mi = typeof(ImportLogInspector).GetMethod("IsPermissionDenied", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.IsTrue((bool)mi.Invoke(null, [new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220) })])!);
        Assert.IsTrue((bool)mi.Invoke(null, [new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80048306) })])!);
        Assert.IsFalse((bool)mi.Invoke(null, [new InvalidOperationException("no")])!);
    }

    [TestMethod]
    public void WorkflowLogInspector_TryParseUtcDate_CoversValidAndInvalid()
    {
        var mi = typeof(WorkflowLogInspector).GetMethod("TryParseUtcDate", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] okArgs = ["2026-05-01T12:00:00Z", default(DateTime)];
        Assert.IsTrue((bool)mi.Invoke(null, okArgs)!);

        object?[] badArgs = ["not-a-date", default(DateTime)];
        Assert.IsFalse((bool)mi.Invoke(null, badArgs)!);
    }

    [TestMethod]
    public void ToolSolutionLayerCommand_BuildArgRows_CoversOptionalRows()
    {
        var cmd = new ToolSolutionLayerCommand();
        var mi = typeof(ToolSolutionLayerCommand).GetMethod("BuildArgRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var rows = (System.Collections.Generic.List<string[]>)mi.Invoke(cmd, [new ToolSolutionLayerCommandArgs
        {
            Solutions = "SolA",
            Output = "out"
        }])!;
        Assert.IsTrue(rows.Count > 0);
    }

    [TestMethod]
    public async Task TaskPcf_ExecuteAsync_CoversInvalidActionAndMissingProject()
    {
        var task = new TaskPcf();
        var r1 = await task.ExecuteAsync(new PcfTaskOptions { Action = "bogus" }, CancellationToken.None);
        Assert.IsFalse(r1.Success);

        var r2 = await task.ExecuteAsync(new PcfTaskOptions { Action = "build", ProjectPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")) }, CancellationToken.None);
        Assert.IsFalse(r2.Success);
    }
}
