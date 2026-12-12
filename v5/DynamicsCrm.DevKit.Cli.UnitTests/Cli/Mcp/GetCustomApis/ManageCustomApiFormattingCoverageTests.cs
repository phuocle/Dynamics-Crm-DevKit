using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Reflection;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetCustomApis;

[TestClass]
public sealed class ManageCustomApiFormattingCoverageTests
{
    private static readonly Type ToolType = typeof(ManageCustomApiTool);
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    [TestMethod]
    public void LookupAndListMappers_FormatSupportedRawValues()
    {
        var lookupName = ToolType.GetMethod("GetLookupName", PrivateStatic)!;
        var lookupId = ToolType.GetMethod("GetLookupId", PrivateStatic)!;
        var refId = Guid.NewGuid();
        Assert.IsNull(lookupName.Invoke(null, [new Entity("customapi"), "ownerid"]));
        var owner = new EntityReference("systemuser", refId) { Name = "Owner" };
        Assert.AreEqual("Owner", lookupName.Invoke(null, [new Entity("customapi") { ["ownerid"] = owner }, "ownerid"]));
        Assert.AreEqual(refId.ToString(), lookupName.Invoke(null, [new Entity("customapi") { ["ownerid"] = refId }, "ownerid"]));
        Assert.AreEqual("raw", lookupName.Invoke(null, [new Entity("customapi") { ["ownerid"] = "raw" }, "ownerid"]));
        Assert.AreEqual(refId.ToString(), lookupId.Invoke(null, [new Entity("customapi") { ["solutionid"] = new EntityReference("solution", refId) }, "solutionid"]));
        Assert.AreEqual(refId.ToString(), lookupId.Invoke(null, [new Entity("customapi") { ["solutionid"] = refId }, "solutionid"]));
        Assert.IsNull(lookupId.Invoke(null, [new Entity("customapi") { ["solutionid"] = "raw" }, "solutionid"]));
        Assert.IsNull(lookupId.Invoke(null, [new Entity("customapi"), "solutionid"]));

        var api = new Entity("customapi", Guid.NewGuid())
        {
            ["uniquename"] = "contoso_Run",
            ["displayname"] = "Run",
            ["bindingtype"] = new OptionSetValue(1),
            ["allowedcustomprocessingsteptype"] = new OptionSetValue(2),
            ["statuscode"] = new OptionSetValue(2),
            ["isfunction"] = true,
            ["isprivate"] = true,
            ["boundentitylogicalname"] = "account",
            ["plugintypeid"] = new EntityReference("plugintype", refId) { Name = "Contoso.Plugin" }
        };
        var mapped = ToolType.GetMethod("MapListEntry", PrivateStatic)!.Invoke(null, [api])!;
        Assert.AreEqual("Entity", mapped.GetType().GetProperty("BindingType")!.GetValue(mapped));
        Assert.AreEqual("Sync and Async", mapped.GetType().GetProperty("ProcessingType")!.GetValue(mapped));
        Assert.AreEqual("Inactive", mapped.GetType().GetProperty("Status")!.GetValue(mapped));
        Assert.AreEqual("Contoso.Plugin", mapped.GetType().GetProperty("PluginType")!.GetValue(mapped));
    }

    [TestMethod]
    public void BindingAndProcessingTypeParsers_AcceptAliasesAndRejectUnknownValues()
    {
        AssertParse("TryParseBindingType", " ", true, 0, null);
        AssertParse("TryParseBindingType", "Entity Collection", true, 2, null);
        AssertParse("TryParseBindingType", "1", true, 1, null);
        AssertParse("TryParseBindingType", "invalid", false, -1, "Invalid binding_type");
        AssertParse("TryParseProcessingType", null, true, 0, null);
        AssertParse("TryParseProcessingType", "Async Only", true, 1, null);
        AssertParse("TryParseProcessingType", "2", true, 2, null);
        AssertParse("TryParseProcessingType", "invalid", false, -1, "Invalid allowed_custom_processing_step_type");
    }

    private static void AssertParse(string methodName, string? input, bool expectedValid, int expectedCode, string? errorFragment)
    {
        var method = ToolType.GetMethod(methodName, PrivateStatic)!;
        object?[] args = [input, 0, null];
        Assert.AreEqual(expectedValid, method.Invoke(null, args));
        Assert.AreEqual(expectedCode, args[1]);
        if (errorFragment == null) Assert.IsNull(args[2]);
        else StringAssert.Contains((string)args[2]!, errorFragment);
    }
}
