using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Reflection;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageView;

[TestClass]
public sealed class ManageViewActionValidationCoverageTests
{
    private static readonly Type ToolType = typeof(ManageViewTool);
    private static readonly BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    [TestMethod]
    public void MutationHandlers_RejectInvalidInputsBeforeAnyDataverseCall()
    {
        var tool = new ManageViewTool(null!, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(true), null!);

        StringAssert.Contains(Text(Invoke(tool, "HandleCreate", "account", "", "", "", "", null, null)), "view_name is required");
        StringAssert.Contains(Text(Invoke(tool, "HandleUpdate", "account", "", "", false, "", "", "", null, null)), "view_id or view_name is required");
        StringAssert.Contains(Text(Invoke(tool, "HandleUpdate", "account", "not-a-guid", "", false, "", "", "", null, null)), "not a valid GUID");
        StringAssert.Contains(Text(Invoke(tool, "HandleRename", "account", "", "", null)), "view_id is required");
        StringAssert.Contains(Text(Invoke(tool, "HandleRename", "account", "bad", "", null)), "not a valid GUID");
        StringAssert.Contains(Text(Invoke(tool, "HandleSetDefault", "account", "", "", null)), "view_id or view_name is required");
        StringAssert.Contains(Text(Invoke(tool, "HandleSetDefault", "account", "bad", "", null)), "not a valid GUID");
        StringAssert.Contains(Text(Invoke(tool, "HandleUndo", "account", "", "a.fetchxml.xml", "a.layoutxml.xml", null)), "view_id is required");
        StringAssert.Contains(Text(Invoke(tool, "HandleUndo", "account", "bad", "", "", null)), "not a valid GUID");
    }

    [TestMethod]
    public void ViewSelectionAndValidationHelpers_CoverExactAndBrokenXmlPaths()
    {
        var exact = new Microsoft.Xrm.Sdk.Entity("savedquery") { ["name"] = " Active Accounts " };
        var contains = new Microsoft.Xrm.Sdk.Entity("savedquery") { ["name"] = "Active Accounts - old" };
        var preferred = (System.Collections.Generic.List<Microsoft.Xrm.Sdk.Entity>)InvokeStatic("PreferExactViewNameMatches", new[] { contains, exact }, "active accounts")!;
        Assert.AreSame(exact, preferred.Single());
        Assert.AreEqual(2, ((System.Collections.Generic.List<Microsoft.Xrm.Sdk.Entity>)InvokeStatic("PreferExactViewNameMatches", new[] { contains, exact }, "none")!).Count);

        Assert.IsNotNull(InvokeStatic("RunValidation",
            "<grid><row id='accountid'><cell name='name' width='150'/></row></grid>",
            "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/></entity></fetch>",
            "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/></entity></fetch>", 0, ""));
        Assert.IsNotNull(InvokeStatic("RunValidation", "<grid>", null,
            "<fetch><entity name='account'><attribute name='name'/></entity></fetch>", 0, ""));
    }

    private static CallToolResult Invoke(ManageViewTool tool, string name, params object?[] args) =>
        (CallToolResult)ToolType.GetMethods(PrivateInstance).Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(tool, args)!;

    private static object? InvokeStatic(string name, params object?[] args) =>
        ToolType.GetMethods(PrivateStatic).Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(null, args);

    private static string Text(CallToolResult result) =>
        ((TextContentBlock)result.Content.First()).Text ?? "";

    [TestMethod]
    public void UpdateAndRename_NonCustomizableManagedSystemView_ReturnsErrorWithoutWriting()
    {
        var viewId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var view = new Microsoft.Xrm.Sdk.Entity("savedquery", viewId)
        {
            ["savedqueryid"] = viewId,
            ["name"] = "Inactive Positions",
            ["returnedtypecode"] = "position",
            ["querytype"] = 0,
            ["fetchxml"] = "<fetch><entity name='position'><attribute name='name'/></entity></fetch>",
            ["layoutxml"] = "<grid name='resultset' object='50' jump='name' select='1' icon='1' preview='1'><row name='result' id='positionid'><cell name='name' width='150' /></row></grid>",
            ["iscustomizable"] = new Microsoft.Xrm.Sdk.BooleanManagedProperty(false),
            ["ismanaged"] = true
        };

        var updateCalled = false;
        using var fake = new DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure.FakeSdkClient
        {
            MirrorDraftReads = true,
            OnRetrieveMultiple = _ => new Microsoft.Xrm.Sdk.EntityCollection(new System.Collections.Generic.List<Microsoft.Xrm.Sdk.Entity> { view }),
            OnUpdate = _ => updateCalled = true
        };

        var tool = new ManageViewTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);

        var updateRes = Invoke(tool, "HandleUpdate", "position", viewId.ToString(), "", false, "", "", "", "New description", null);
        Assert.IsTrue(updateRes.IsError == true, Text(updateRes));
        StringAssert.Contains(Text(updateRes), "iscustomizable is false");
        StringAssert.Contains(Text(updateRes), "Inactive Positions");
        Assert.IsFalse(updateCalled, "Update must not be called on non-customizable view.");

        var renameRes = Invoke(tool, "HandleRename", "position", viewId.ToString(), "Renamed Positions", null);
        Assert.IsTrue(renameRes.IsError == true, Text(renameRes));
        StringAssert.Contains(Text(renameRes), "iscustomizable is false");
        StringAssert.Contains(Text(renameRes), "Inactive Positions");
        Assert.IsFalse(updateCalled, "Rename must not be called on non-customizable view.");
    }
}
