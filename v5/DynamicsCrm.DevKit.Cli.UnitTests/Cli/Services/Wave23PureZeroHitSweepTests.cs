#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.IO;
using System.Reflection;
using System.ServiceModel;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave23PureZeroHitSweepTests
{
    [TestMethod]
    public void BulkAndDupDetect_StaticKeyArrays_AreInitialized()
    {
        Assert.IsTrue(BulkBatchOperations.UpdateOnlyKeys.Length > 0);
        Assert.IsTrue(BulkBatchOperations.SetStateKeys.Length > 0);
        Assert.IsTrue(BulkBatchOperations.AssignKeys.Length > 0);
        Assert.IsTrue(BulkBatchOperations.AssociationKeys.Length > 0);
        Assert.IsTrue(DuplicateDetectionOperations.PayloadKeys.Length > 0);
    }

    [TestMethod]
    public void DuplicateDetection_BuildBusinessEntityFromPayload_CoversFallbackTypesAndErrors()
    {
        var mi = typeof(DuplicateDetectionOperations).GetMethod("BuildBusinessEntityFromPayload", BindingFlags.Static | BindingFlags.NonPublic)!;
        var fake = new FakeSdkClient();
        fake.OnExecute = _ => throw new InvalidOperationException("no metadata");

        // Empty fields_json
        object?[] args1 = [fake.Client, "account", McpPayload.From(JsonNode.Parse("""{"fields_json":"   "}""") as JsonObject), null, null];
        mi.Invoke(null, args1);
        Assert.IsNotNull(args1[4]);

        // Fallback dictionary with all JSON value kinds
        var payload = McpPayload.From(JsonNode.Parse("""{"fields_json":"{\"name\":\"Contoso\",\"emp\":10,\"rev\":12.5,\"active\":true,\"off\":false,\"empty\":null,\"extra\":{\"a\":1}}"}""") as JsonObject);
        object?[] args2 = [fake.Client, "account", payload, Guid.NewGuid(), null];
        var ent = (Entity)mi.Invoke(null, args2)!;
        Assert.AreEqual("Contoso", ent["name"]);
        Assert.IsNull(args2[4]);

        // Invalid JSON in fallback
        var bad = McpPayload.From(JsonNode.Parse("""{"fields_json":"{bad"}""") as JsonObject);
        object?[] args3 = [fake.Client, "account", bad, null, null];
        mi.Invoke(null, args3);
        Assert.IsNotNull(args3[4]);

        // Empty JSON object in fallback
        var emptyObj = McpPayload.From(JsonNode.Parse("""{"fields_json":"{}"}""") as JsonObject);
        object?[] args4 = [fake.Client, "account", emptyObj, null, null];
        mi.Invoke(null, args4);
        Assert.IsNotNull(args4[4]);
    }

    [TestMethod]
    public void TaskDocumentCodeGenerator_GetStageRank_CoversAllRanks()
    {
        var mi = typeof(TaskDocumentCodeGenerator).GetMethod("GetStageRank", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.AreEqual(10, mi.Invoke(null, ["PreValidation", ""]));
        Assert.AreEqual(20, mi.Invoke(null, ["PreOperation", ""]));
        Assert.AreEqual(40, mi.Invoke(null, ["PostOperation", ""]));
        Assert.AreEqual(45, mi.Invoke(null, ["PostAsync", ""]));
        Assert.AreEqual(10, mi.Invoke(null, ["", "MyNs.PreValidation"]));
        Assert.AreEqual(20, mi.Invoke(null, ["", "MyNs.Pre"]));
        Assert.AreEqual(40, mi.Invoke(null, ["", "MyNs.Post"]));
        Assert.AreEqual(45, mi.Invoke(null, ["", "MyNs.PostAsync"]));
        Assert.AreEqual(99, mi.Invoke(null, ["Other", "Other"]));
    }

    [TestMethod]
    public void RegionalSettingValidation_NormalizeDateFormat_CoversAllBranches()
    {
        var mi = typeof(RegionalSettingValidation).GetMethod("NormalizeDateFormat", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.AreEqual("yyyy-MM-dd", mi.Invoke(null, ["yyyy-MM-dd", "/"]));
        Assert.AreEqual("yyyy/MM/dd", mi.Invoke(null, ["y/m/d?", "/"]));
        Assert.AreEqual("yyyy-MM-dd", mi.Invoke(null, ["y/m/d?", "-"]));
        Assert.AreEqual("MM/dd/yyyy", mi.Invoke(null, ["M/d/y?", "/"]));
        Assert.AreEqual("MM-dd-yyyy", mi.Invoke(null, ["M/d/y?", "-"]));
        Assert.AreEqual("dd-MM-yyyy", mi.Invoke(null, ["", "-"]));
        Assert.AreEqual("dd.MM.yyyy", mi.Invoke(null, ["", "."]));
        Assert.AreEqual("dd/MM/yyyy", mi.Invoke(null, ["", "/"]));
    }

    [TestMethod]
    public void ManageAssetsTool_GetOptionalCategoryList_CoversAllBranches()
    {
        var mi = typeof(ManageAssetsTool).GetMethod("GetOptionalCategoryList", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.IsNull(mi.Invoke(null, [McpPayload.From(null), "categories"]));
        var arr = (string[]?)mi.Invoke(null, [McpPayload.From(JsonNode.Parse("""{"categories":[1,"2","Sales"]}""") as JsonObject), "categories"]);
        Assert.IsNotNull(arr);
        Assert.AreEqual(3, arr!.Length);
        var str = (string[]?)mi.Invoke(null, [McpPayload.From(JsonNode.Parse("""{"categories":"1,2"}""") as JsonObject), "categories"]);
        Assert.IsNotNull(str);
    }

    [TestMethod]
    public void ManageUiTool_ParseOptionalIntArray_CoversAllBranches()
    {
        var mi = typeof(ManageUiTool).GetMethod("ParseOptionalIntArray", BindingFlags.Static | BindingFlags.NonPublic)!;
        var p1 = McpPayload.From(JsonNode.Parse("""{"vals":[1,2,3]}""") as JsonObject);
        var res1 = (int[]?)mi.Invoke(null, [p1, "vals"]);
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, res1);

        var p2 = McpPayload.From(JsonNode.Parse("""{"vals":"4,5"}""") as JsonObject);
        Assert.ThrowsExactly<TargetInvocationException>(() => mi.Invoke(null, [p2, "vals"]));

        Assert.IsNull(mi.Invoke(null, [McpPayload.From(null), "vals"]));
    }

    [TestMethod]
    public void ClassicActionOperations_CoerceToJsonObject_CoversJsonAndInvalid()
    {
        var mi = typeof(ClassicActionOperations).GetMethod("CoerceToJsonObject", BindingFlags.Static | BindingFlags.NonPublic)!;
        var issueListType = mi.GetParameters()[2].ParameterType;
        var issues = Activator.CreateInstance(issueListType)!;
        Assert.IsNotNull(mi.Invoke(null, [JsonNode.Parse("""{"a":1}""")!, "def", issues]));
        Assert.IsNotNull(mi.Invoke(null, [JsonValue.Create("{\"a\":1}")!, "def", issues]));
        Assert.IsNull(mi.Invoke(null, [JsonValue.Create("{bad")!, "def", issues]));
        Assert.IsNull(mi.Invoke(null, [JsonNode.Parse("[]")!, "def", issues]));
    }

    [TestMethod]
    public void SolutionHistoryInspector_IsPermissionDenied_CoversAllErrorCodes()
    {
        var mi = typeof(SolutionHistoryInspector).GetMethod("IsPermissionDenied", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.IsTrue((bool)mi.Invoke(null, [new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220) })])!);
        Assert.IsTrue((bool)mi.Invoke(null, [new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80048306) })])!);
        Assert.IsTrue((bool)mi.Invoke(null, [new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x8004021F) })])!);
        Assert.IsFalse((bool)mi.Invoke(null, [new InvalidOperationException("other")])!);
    }

    [TestMethod]
    public void WordTemplateBuilder_BuildBlank_GeneratesValidDocx()
    {
        var meta = new EntityMetadata { LogicalName = "account" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(meta, (int?)1);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "name" }
        });
        var res = WordTemplateBuilder.BuildBlank(meta, null);
        Assert.IsNotNull(res);
        Assert.IsTrue(res.PackageBytes.Length > 0);
    }

    [TestMethod]
    public void McpDeletePipeline_SaveBinaryBackup_WritesFileAndReturnsPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "devkit-bin-bak-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var (contentPath, metaPath) = McpDeletePipeline.SaveBinaryBackup(
                dir, "default", "webresource", Guid.NewGuid(), "delete", ".js", "console.log(1);"u8.ToArray(), new { name = "new_test" });
            Assert.IsTrue(File.Exists(contentPath));
            Assert.IsTrue(File.Exists(metaPath));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
