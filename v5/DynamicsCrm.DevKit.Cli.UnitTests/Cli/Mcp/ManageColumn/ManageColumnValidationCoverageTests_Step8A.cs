#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn;

[TestClass]
public sealed class ManageColumnValidationCoverageTests_Step8A
{
    // =========================================================================
    // L224.1: String Json, PhoneticGuide, VersionNumber
    // =========================================================================

    [TestMethod]
    public void L224_1_StringFormats_ResolveJsonPhoneticGuideVersionNumber_PreferFormatName()
    {
        var jsonFmt = ColumnFormatValidationHelper.ResolveStringFormat("Json", out var jsonErr);
        Assert.IsNull(jsonErr);
        Assert.AreEqual(StringFormatName.Json.Value, jsonFmt.Value);

        var phoneticFmt = ColumnFormatValidationHelper.ResolveStringFormat("PhoneticGuide", out var phoneticErr);
        Assert.IsNull(phoneticErr);
        Assert.AreEqual(StringFormatName.PhoneticGuide.Value, phoneticFmt.Value);

        var versionFmt = ColumnFormatValidationHelper.ResolveStringFormat("VersionNumber", out var versionErr);
        Assert.IsNull(versionErr);
        Assert.AreEqual(StringFormatName.VersionNumber.Value, versionFmt.Value);

        ColumnFormatValidationHelper.ResolveStringFormat("NotAFormat", out var badErr);
        Assert.IsNotNull(badErr);

        // Prefer FormatName over Format because Dataverse can return Format=Text for Json
        var meta = new StringAttributeMetadata
        {
            Format = StringFormat.Text,
            FormatName = StringFormatName.Json
        };
        Assert.AreEqual("Json", ColumnFormatValidationHelper.GetEffectiveStringFormatName(meta));
    }

    [TestMethod]
    public void L224_1_StringPhoneticGuide_RejectedOnCreateAndUpdate_ZeroWrites()
    {
        var sqlEntity = CreateEntity("account", "Standard", new StringAttributeMetadata
        {
            LogicalName = "devkit_code",
            FormatName = StringFormatName.Text,
            MaxLength = 100
        });
        var org = new TrackingStep8AOrgService(sqlEntity);
        var tool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);

        // Create with PhoneticGuide -> rejected, 0 writes
        var createResult = tool.manage_column(
            entity_name: "account",
            attribute_type: "string",
            display_name: "Yomi Custom",
            solution_name: "devkit",
            format: "PhoneticGuide");
        AssertError(createResult, "PhoneticGuide");
        Assert.AreEqual(0, org.WriteCount, "Rejected PhoneticGuide create must execute 0 writes.");

        // Update Text -> PhoneticGuide -> rejected, 0 writes
        var updateResult = tool.manage_column(
            entity_name: "account",
            logical_name: "devkit_code",
            format: "PhoneticGuide");
        AssertError(updateResult, "PhoneticGuide");
        Assert.AreEqual(0, org.WriteCount, "Rejected PhoneticGuide update must execute 0 writes.");
    }

    [TestMethod]
    public void L224_1_StringJsonAndVersionNumber_ProviderGuardsAndVersionWarning_ZeroWrites()
    {
        var virtualEntity = CreateEntity("devkit_vtable", "Virtual");
        var virtualOrg = new TrackingStep8AOrgService(virtualEntity);
        var virtualTool = new ManageColumnTool(virtualOrg, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!) { ExternalName = "ext_col" };

        AssertError(virtualTool.manage_column("devkit_vtable", attribute_type: "string", display_name: "Payload", solution_name: "devkit", format: "Json"), "Json");
        AssertError(virtualTool.manage_column("devkit_vtable", attribute_type: "string", display_name: "Ver", solution_name: "devkit", format: "VersionNumber"), "VersionNumber");
        Assert.AreEqual(0, virtualOrg.WriteCount);

        // Unknown provider (null EntityMetadata) rejected
        var (unknownJsonErr, _) = ColumnFormatValidationHelper.ValidateStringFormatForOperation(StringFormatName.Json, null, isUpdate: false);
        Assert.IsNotNull(unknownJsonErr);
        var (unknownVerErr, _) = ColumnFormatValidationHelper.ValidateStringFormatForOperation(StringFormatName.VersionNumber, null, isUpdate: false);
        Assert.IsNotNull(unknownVerErr);

        // SQL provider: Json allowed (DryRun, 0 writes), VersionNumber allowed with warning (DryRun, 0 writes)
        var sqlEntity = CreateEntity("account", "Standard");
        var sqlOrg = new TrackingStep8AOrgService(sqlEntity);
        var dryTool = new ManageColumnTool(sqlOrg, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!);

        var jsonDry = dryTool.manage_column("account", attribute_type: "string", display_name: "Json Payload", solution_name: "devkit", format: "Json");
        AssertSuccess(jsonDry, "Would CREATE String column");
        Assert.AreEqual(0, sqlOrg.WriteCount);

        var verDry = dryTool.manage_column("account", attribute_type: "string", display_name: "App Version", solution_name: "devkit", format: "VersionNumber");
        AssertSuccess(verDry, "warning");
        Assert.AreEqual(0, sqlOrg.WriteCount);
    }

    // =========================================================================
    // L224.2: Memo Json and Email
    // =========================================================================

    [TestMethod]
    public void L224_2_MemoFormats_EmailValidAndJsonElasticOnly_ZeroWrites()
    {
        // Email is valid on SQL
        var sqlEntity = CreateEntity("account", "Standard");
        var sqlOrg = new TrackingStep8AOrgService(sqlEntity);
        var sqlDryTool = new ManageColumnTool(sqlOrg, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!);

        var emailResult = sqlDryTool.manage_column("account", attribute_type: "memo", display_name: "Email Body", solution_name: "devkit", format: "Email");
        AssertSuccess(emailResult, "Would CREATE Memo column");
        Assert.AreEqual(0, sqlOrg.WriteCount);

        // Memo Json on SQL -> REJECTED (0 writes, no silent downgrade to Text)
        var sqlLiveTool = new ManageColumnTool(sqlOrg, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);
        var sqlJsonResult = sqlLiveTool.manage_column("account", attribute_type: "memo", display_name: "Json Blob", solution_name: "devkit", format: "Json");
        AssertError(sqlJsonResult, "Elastic");
        Assert.AreEqual(0, sqlOrg.WriteCount, "Memo Json on SQL must execute 0 writes.");

        // Memo Json on Unknown provider -> REJECTED
        var unknownErr = ColumnFormatValidationHelper.ValidateMemoFormatForProvider(MemoFormatName.Json, null);
        Assert.IsNotNull(unknownErr);
        StringAssert.Contains(unknownErr, "Elastic");

        // Memo Json on Elastic -> ALLOWED (DryRun, 0 writes)
        var elasticEntity = CreateEntity("flowrun", "Elastic");
        var elasticOrg = new TrackingStep8AOrgService(elasticEntity);
        var elasticDryTool = new ManageColumnTool(elasticOrg, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!);
        var elasticJsonResult = elasticDryTool.manage_column("flowrun", attribute_type: "memo", display_name: "Json Blob", solution_name: "devkit", format: "Json");
        AssertSuccess(elasticJsonResult, "Would CREATE Memo column");
        Assert.AreEqual(0, elasticOrg.WriteCount);
    }

    [TestMethod]
    public void L224_2_MemoUpdate_JsonRejectedOnSqlAllowedOnElastic_ZeroWrites()
    {
        var sqlMemo = new MemoAttributeMetadata { LogicalName = "devkit_notes", FormatName = MemoFormatName.Text, MaxLength = 2000 };
        var sqlEntity = CreateEntity("account", "Standard", sqlMemo);
        var sqlOrg = new TrackingStep8AOrgService(sqlEntity);
        var sqlTool = new ManageColumnTool(sqlOrg, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);

        var sqlUpdate = sqlTool.manage_column("account", logical_name: "devkit_notes", format: "Json");
        AssertError(sqlUpdate, "Elastic");
        Assert.AreEqual(0, sqlOrg.WriteCount);
        Assert.AreEqual("Text", ColumnFormatValidationHelper.GetEffectiveMemoFormatName(sqlMemo));

        var elasticMemo = new MemoAttributeMetadata { LogicalName = "devkit_notes", FormatName = MemoFormatName.Text, MaxLength = 2000 };
        var elasticEntity = CreateEntity("flowrun", "Elastic", elasticMemo);
        var elasticOrg = new TrackingStep8AOrgService(elasticEntity);
        var elasticTool = new ManageColumnTool(elasticOrg, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!);

        var elasticUpdate = elasticTool.manage_column("flowrun", logical_name: "devkit_notes", format: "Json");
        AssertSuccess(elasticUpdate, "Format: Text -> Json");
        Assert.AreEqual(0, elasticOrg.WriteCount);
    }

    // =========================================================================
    // L226.1: ImeMode
    // =========================================================================

    [TestMethod]
    public void L226_1_ImeMode_AllowedOnlyOnSixTypes_RejectsOthersAndOutOfRange_ZeroWrites()
    {
        var org = new TrackingStep8AOrgService(CreateEntity("account", "Standard"));

        // Invalid enum values rejected immediately (0 writes)
        foreach (var bad in new[] { "0", "99", "Enabled", "None", "InvalidMode" })
        {
            var tool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!) { ImeModeValue = bad };
            AssertError(tool.manage_column("account", attribute_type: "string", display_name: "Code", solution_name: "devkit"), "Invalid ime_mode");
        }

        // Disallowed column types rejected (0 writes)
        foreach (var unsupportedType in new[] { "integer", "bigint", "boolean", "lookup", "customer", "picklist", "multipicklist", "image", "file" })
        {
            var tool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!) { ImeModeValue = "Active" };
            AssertError(tool.manage_column("account", attribute_type: unsupportedType, display_name: "Col", solution_name: "devkit"), "ime_mode is not supported");
        }

        Assert.AreEqual(0, org.WriteCount);

        // Allowed 6 column types succeed in DryRun with all 4 valid enum values
        var allowedTypes = new[] { "string", "memo", "datetime", "decimal", "double", "money" };
        var validModes = new[] { "Auto", "Inactive", "Active", "Disabled" };
        for (int i = 0; i < allowedTypes.Length; i++)
        {
            var mode = validModes[i % validModes.Length];
            var tool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!) { ImeModeValue = mode };
            var res = tool.manage_column("account", attribute_type: allowedTypes[i], display_name: $"Col {i}", solution_name: "devkit");
            AssertSuccess(res, "Would CREATE");
        }
        Assert.AreEqual(0, org.WriteCount);
    }

    [TestMethod]
    public void L226_1_ImeMode_DistinguishesOmittedFromAuto_NeverHardCodesDisabled()
    {
        // Omitted ImeMode parses to null (not Auto, not Disabled)
        Assert.IsTrue(ColumnFormatValidationHelper.ParseImeMode("", out var omitted, out var omittedErr));
        Assert.IsNull(omitted);
        Assert.IsNull(omittedErr);

        Assert.IsTrue(ColumnFormatValidationHelper.ParseImeMode("Auto", out var autoMode, out var autoErr));
        Assert.AreEqual(ImeMode.Auto, autoMode);
        Assert.IsNull(autoErr);

        // Update with omitted ime_mode leaves existing ImeMode untouched
        var strMeta = new StringAttributeMetadata
        {
            LogicalName = "devkit_name",
            DisplayName = new Label("Old", 1033),
            ImeMode = ImeMode.Active
        };
        var entity = CreateEntity("account", "Standard", strMeta);
        var org = new TrackingStep8AOrgService(entity);

        var omittedTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!);
        var res1 = omittedTool.manage_column("account", logical_name: "devkit_name", display_name: "New");
        AssertSuccess(res1, "DisplayName");
        Assert.AreEqual(ImeMode.Active, strMeta.ImeMode, "Omitted ime_mode must not overwrite existing ImeMode.");

        // Explicit Auto changes Active -> Auto
        var autoTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!) { ImeModeValue = "Auto" };
        var res2 = autoTool.manage_column("account", logical_name: "devkit_name");
        AssertSuccess(res2, "ImeMode: Active -> Auto");
        Assert.AreEqual(ImeMode.Auto, strMeta.ImeMode);
        Assert.AreEqual(0, org.WriteCount);
    }

    // =========================================================================
    // L226.2: Boolean TrueOption / FalseOption independent Color & Description
    // =========================================================================

    [TestMethod]
    public void L226_2_BooleanCreate_SetsIndependentColorAndDescription_RejectsInvalidHexAndNonBoolean()
    {
        var entity = CreateEntity("account", "Standard");
        var org = new TrackingStep8AOrgService(entity);

        // Invalid hex color rejected (0 writes)
        var badHexTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!) { TrueColor = "not-a-color" };
        AssertError(badHexTool.manage_column("account", attribute_type: "boolean", display_name: "Is Vip", solution_name: "devkit"), "Invalid true_color");

        // Non-boolean attribute_type rejected (0 writes)
        var nonBoolTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!) { TrueColor = "#00AA00" };
        AssertError(nonBoolTool.manage_column("account", attribute_type: "string", display_name: "Name", solution_name: "devkit"), "only supported for attribute_type 'boolean'");
        Assert.AreEqual(0, org.WriteCount);

        // Live create attaches independent Color & Description to TrueOption and FalseOption
        var createTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!)
        {
            TrueColor = "#00AA00",
            FalseColor = "#CC0000",
            TrueDescription = "Customer is VIP",
            FalseDescription = "Standard customer"
        };
        var createRes = createTool.manage_column("account", attribute_type: "boolean", display_name: "Is Vip", solution_name: "devkit", true_label: "VIP", false_label: "Regular");
        AssertSuccess(createRes, "Created Boolean column");

        var createdAttr = org.CreatedAttributes.OfType<BooleanAttributeMetadata>().Single();
        Assert.AreEqual("#00AA00", createdAttr.OptionSet.TrueOption.Color);
        Assert.AreEqual("Customer is VIP", createdAttr.OptionSet.TrueOption.Description.LocalizedLabels[0].Label);
        Assert.AreEqual("#CC0000", createdAttr.OptionSet.FalseOption.Color);
        Assert.AreEqual("Standard customer", createdAttr.OptionSet.FalseOption.Description.LocalizedLabels[0].Label);
    }

    [TestMethod]
    public void L226_2_BooleanUpdate_SingleSidePreservesOtherSideAndDefault_NoWholeSetReplaceOnRejection()
    {
        var boolMeta = new BooleanAttributeMetadata
        {
            LogicalName = "devkit_isvip",
            DefaultValue = true,
            OptionSet = new BooleanOptionSetMetadata(
                new OptionMetadata(new Label("Yes", 1033), 1) { Color = "#0000FF" },
                new OptionMetadata(new Label("No", 1033), 0) { Color = "#999999", Description = new Label("Keep me", 1033) })
        };
        var entity = CreateEntity("account", "Standard", boolMeta);
        var org = new TrackingStep8AOrgService(entity);
        var webApi = new TrackingWebApiExecutor();

        // Update ONLY TrueColor & TrueDescription via Web API UpdateOptionValue
        var updateTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), webApi)
        {
            TrueColor = "#00AA00",
            TrueDescription = "Updated true desc"
        };
        var res = updateTool.manage_column("account", logical_name: "devkit_isvip");
        AssertSuccess(res, "Updated column 'devkit_isvip'");

        // Verify Web API UpdateOptionValue called ONLY for Value=1 (TrueOption), never replacing whole OptionSet
        Assert.AreEqual(1, webApi.Calls.Count);
        Assert.AreEqual("UpdateOptionValue", webApi.Calls[0].Route);
        StringAssert.Contains(webApi.Calls[0].Body, "\"Value\":1");
        StringAssert.Contains(webApi.Calls[0].Body, "\"Color\":\"#00AA00\"");
        Assert.AreEqual(0, org.UpdatedAttributes.Count, "Single-side Color/Description update must not replace whole OptionSet via UpdateAttributeRequest.");
        Assert.AreEqual(true, boolMeta.DefaultValue, "DefaultValue must be preserved.");
        Assert.AreEqual("No", boolMeta.OptionSet.FalseOption.Label.LocalizedLabels[0].Label);
        Assert.AreEqual("#999999", boolMeta.OptionSet.FalseOption.Color);

        // When API rejects UpdateOptionValue, return error without replacing whole OptionSet
        var rejectingWebApi = new TrackingWebApiExecutor { ThrowOnExecute = new InvalidOperationException("UpdateOptionValue rejected for Boolean") };
        var failTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), rejectingWebApi)
        {
            FalseColor = "#FF0000"
        };
        var failRes = failTool.manage_column("account", logical_name: "devkit_isvip");
        AssertError(failRes, "Failed to update Boolean FalseOption");
        Assert.AreEqual(0, org.UpdatedAttributes.Count, "Must not fall back to replacing whole BooleanOptionSetMetadata when API rejects.");
    }

    // =========================================================================
    // L226.3: BigInt exact Int64 parsing & read-only min/max guard
    // =========================================================================

    [TestMethod]
    public void L226_3_BigInt_ExactInt64ParsingNeverViaDouble()
    {
        // Exact Int64 boundaries and values beyond 2^53 (where double rounds)
        Assert.IsTrue(ColumnFormatValidationHelper.TryParseExactInt64("-9223372036854775808", out var minVal, out var err1));
        Assert.AreEqual(long.MinValue, minVal);
        Assert.IsNull(err1);

        Assert.IsTrue(ColumnFormatValidationHelper.TryParseExactInt64("9223372036854775807", out var maxVal, out var err2));
        Assert.AreEqual(long.MaxValue, maxVal);
        Assert.IsNull(err2);

        Assert.IsTrue(ColumnFormatValidationHelper.TryParseExactInt64("9007199254740993", out var beyondDouble, out var err3));
        Assert.AreEqual(9007199254740993L, beyondDouble);
        Assert.IsNull(err3);

        // Overflow rejected
        Assert.IsFalse(ColumnFormatValidationHelper.TryParseExactInt64("9223372036854775808", out _, out var overflowErr));
        StringAssert.Contains(overflowErr!, "outside the Int64 range");

        // Decimal / scientific notation rejected (never via double)
        Assert.IsFalse(ColumnFormatValidationHelper.TryParseExactInt64("1e18", out _, out var sciErr));
        Assert.IsNotNull(sciErr);
        Assert.IsFalse(ColumnFormatValidationHelper.TryParseExactInt64("100.5", out _, out var decErr));
        Assert.IsNotNull(decErr);

        // Inverted bounds rejected
        var invertedErr = ColumnFormatValidationHelper.ValidateInt64Bounds("100", "50", out _, out _);
        Assert.IsNotNull(invertedErr);
        StringAssert.Contains(invertedErr, "cannot be greater than");
    }

    [TestMethod]
    public void L226_3_BigInt_RejectsArbitraryMinMaxSetters_SurfacesSdkBounds_ZeroWrites()
    {
        var existingBigInt = new BigIntAttributeMetadata { LogicalName = "devkit_counter" };
        var entity = CreateEntity("account", "Standard", existingBigInt);
        var org = new TrackingStep8AOrgService(entity);

        // Create with min_value / RawMaxValue -> rejected (0 writes)
        var createBlocked = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!)
        {
            RawMinValue = "0",
            RawMaxValue = "9007199254740993"
        };
        AssertError(createBlocked.manage_column("account", attribute_type: "bigint", display_name: "Big Counter", solution_name: "devkit"), "no public setter");

        // Update with min_value -> rejected (0 writes)
        var updateBlocked = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);
        AssertError(updateBlocked.manage_column("account", logical_name: "devkit_counter", min_value: 10), "no public setter");
        Assert.AreEqual(0, org.WriteCount);

        // Create without min/max -> DryRun succeeds and surfaces exact SDK Int64 bounds strings
        var dryTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!);
        var dryRes = dryTool.manage_column("account", attribute_type: "bigint", display_name: "Big Counter", solution_name: "devkit");
        AssertSuccess(dryRes, "Would CREATE BigInt column");
        var json = JsonSerializer.Serialize(dryRes.StructuredContent);
        StringAssert.Contains(json, "-9223372036854775808");
        StringAssert.Contains(json, "9223372036854775807");
        Assert.AreEqual(0, org.WriteCount);
    }

    // =========================================================================
    // L226.4: Picklist default_value = -1 guard
    // =========================================================================

    [TestMethod]
    public void L226_4_Picklist_RejectsMinusOneSentinel_AllowsZeroOnlyWhenOptionExists_ZeroWrites()
    {
        var picklistNoZero = new PicklistAttributeMetadata
        {
            LogicalName = "new_priority",
            DefaultFormValue = 10,
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new OptionMetadata(new Label("Low", 1033), 10),
                new OptionMetadata(new Label("High", 1033), 20)
            })
        };
        var picklistWithZero = new PicklistAttributeMetadata
        {
            LogicalName = "new_level",
            DefaultFormValue = 10,
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new OptionMetadata(new Label("None", 1033), 0),
                new OptionMetadata(new Label("Low", 1033), 10)
            })
        };
        var multiSelect = new MultiSelectPicklistAttributeMetadata
        {
            LogicalName = "new_tags",
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new OptionMetadata(new Label("Tag A", 1033), 10)
            })
        };

        var entity = CreateEntity("account", "Standard", picklistNoZero, picklistWithZero, multiSelect);
        var org = new TrackingStep8AOrgService(entity);
        var liveTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);

        // new_priority=10, default_value=-1 -> rejected (0 writes), keeps 10
        AssertError(liveTool.manage_column("account", logical_name: "new_priority", default_value: "-1"), "-1");
        Assert.AreEqual(10, picklistNoZero.DefaultFormValue);
        Assert.AreEqual(0, org.WriteCount);

        // default_value=0 when option 0 does NOT exist -> rejected (0 writes)
        AssertError(liveTool.manage_column("account", logical_name: "new_priority", default_value: "0"), "does not match any existing option");
        Assert.AreEqual(10, picklistNoZero.DefaultFormValue);
        Assert.AreEqual(0, org.WriteCount);

        // MultiSelectPicklist rejects default_value (including -1 and 10) with 0 writes
        AssertError(liveTool.manage_column("account", logical_name: "new_tags", default_value: "-1"), "not supported for multipicklist");
        AssertError(liveTool.manage_column("account", logical_name: "new_tags", default_value: "10"), "not supported for multipicklist");
        Assert.AreEqual(0, org.WriteCount);

        // Omitting default_value keeps existing 10 (DryRun)
        var dryTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!);
        var omitRes = dryTool.manage_column("account", logical_name: "new_priority", display_name: "Priority");
        AssertSuccess(omitRes, "DisplayName");
        Assert.AreEqual(10, picklistNoZero.DefaultFormValue);

        // default_value=0 when option 0 DOES exist -> accepted (DryRun, 0 writes)
        var zeroRes = dryTool.manage_column("account", logical_name: "new_level", default_value: "0");
        AssertSuccess(zeroRes, "DefaultFormValue: 10 -> 0");
        Assert.AreEqual(0, picklistWithZero.DefaultFormValue);
        Assert.AreEqual(0, org.WriteCount);

        // Create picklist with default_value=-1 -> rejected (0 writes)
        AssertError(liveTool.manage_column("account", attribute_type: "picklist", display_name: "Status", solution_name: "devkit",
            options: "[{\"label\":\"Low\",\"value\":10}]", default_value: "-1"), "-1");
        Assert.AreEqual(0, org.WriteCount);
    }

    // =========================================================================
    // Test Helpers
    // =========================================================================

    private static EntityMetadata CreateEntity(string logicalName, string tableType, params AttributeMetadata[] attributes)
    {
        var entity = new EntityMetadata { LogicalName = logicalName, SchemaName = logicalName };
        SetProperty(entity, "TableType", tableType);
        if (string.Equals(tableType, "Elastic", StringComparison.OrdinalIgnoreCase))
            SetProperty(entity, "DataProviderId", GetTablesTool.ElasticDataProviderId);
        SetProperty(entity, "Attributes", attributes ?? Array.Empty<AttributeMetadata>());
        return entity;
    }

    private static void SetProperty(object target, string propertyName, object? value)
    {
        var prop = target.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        prop?.SetValue(target, value);
    }

    private static void AssertError(CallToolResult result, string expectedText)
    {
        Assert.IsTrue(result.IsError == true, $"Expected error containing '{expectedText}', got success: {GetText(result)}");
        StringAssert.Contains(GetText(result), expectedText);
    }

    private static void AssertSuccess(CallToolResult result, string expectedText)
    {
        Assert.IsFalse(result.IsError == true, $"Expected success containing '{expectedText}', got error: {GetText(result)}");
        StringAssert.Contains(GetText(result), expectedText);
    }

    private static string GetText(CallToolResult result) =>
        result.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    private sealed class TrackingStep8AOrgService : IOrganizationService
    {
        private readonly EntityMetadata _entity;
        public int WriteCount { get; private set; }
        public List<AttributeMetadata> CreatedAttributes { get; } = new();
        public List<AttributeMetadata> UpdatedAttributes { get; } = new();

        public TrackingStep8AOrgService(EntityMetadata entity) => _entity = entity;

        public Guid Create(Entity entity) { WriteCount++; return Guid.NewGuid(); }
        public void Update(Entity entity) { WriteCount++; }
        public void Delete(string entityName, Guid id) { WriteCount++; }
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { WriteCount++; }
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { WriteCount++; }
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            if (string.Equals(entityName, "publisher", StringComparison.OrdinalIgnoreCase))
                return new Entity("publisher", id) { ["customizationprefix"] = "devkit", ["customizationoptionvalueprefix"] = 10000 };
            return new Entity(entityName, id);
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is QueryExpression qe)
            {
                if (string.Equals(qe.EntityName, "organization", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection(new[] { new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } });

                if (string.Equals(qe.EntityName, "solution", StringComparison.OrdinalIgnoreCase))
                {
                    var pubId = Guid.NewGuid();
                    var sol = new Entity("solution", Guid.NewGuid())
                    {
                        ["uniquename"] = "devkit",
                        ["friendlyname"] = "DevKit",
                        ["ismanaged"] = false,
                        ["publisherid"] = new EntityReference("publisher", pubId),
                        ["pub.customizationprefix"] = new AliasedValue("publisher", "customizationprefix", "devkit"),
                        ["pub.customizationoptionvalueprefix"] = new AliasedValue("publisher", "customizationoptionvalueprefix", 10000)
                    };
                    return new EntityCollection(new[] { sol });
                }

                if (string.Equals(qe.EntityName, "publisher", StringComparison.OrdinalIgnoreCase))
                {
                    var pub = new Entity("publisher", Guid.NewGuid())
                    {
                        ["customizationprefix"] = "devkit",
                        ["customizationoptionvalueprefix"] = 10000
                    };
                    return new EntityCollection(new[] { pub });
                }
            }
            return new EntityCollection();
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            switch (request)
            {
                case RetrieveAllEntitiesRequest:
                {
                    var resp = new RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[] { _entity };
                    return resp;
                }
                case RetrieveEntityRequest req when string.Equals(req.LogicalName, _entity.LogicalName, StringComparison.OrdinalIgnoreCase):
                {
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = _entity;
                    return resp;
                }
                case RetrieveAttributeRequest req:
                {
                    var match = _entity.Attributes?.FirstOrDefault(a =>
                        (!string.IsNullOrEmpty(req.LogicalName) && string.Equals(a.LogicalName, req.LogicalName, StringComparison.OrdinalIgnoreCase)) ||
                        (req.MetadataId != Guid.Empty && a.MetadataId == req.MetadataId));
                    if (match == null)
                        throw new InvalidOperationException($"Attribute '{req.LogicalName}' does not exist.");
                    var resp = new RetrieveAttributeResponse();
                    resp.Results["AttributeMetadata"] = match;
                    return resp;
                }
                case CreateAttributeRequest createReq:
                {
                    WriteCount++;
                    var id = Guid.NewGuid();
                    createReq.Attribute.MetadataId = id;
                    CreatedAttributes.Add(createReq.Attribute);
                    var resp = new CreateAttributeResponse();
                    resp.Results["AttributeId"] = id;
                    return resp;
                }
                case UpdateAttributeRequest updateReq:
                {
                    WriteCount++;
                    UpdatedAttributes.Add(updateReq.Attribute);
                    return new UpdateAttributeResponse();
                }
                case UpdateOptionValueRequest:
                case PublishXmlRequest:
                case AddSolutionComponentRequest:
                {
                    WriteCount++;
                    return new OrganizationResponse();
                }
                default:
                    throw new NotSupportedException($"Unexpected request: {request.GetType().Name}");
            }
        }
    }

    private sealed class TrackingWebApiExecutor : IWebApiExecutor
    {
        public List<(HttpMethod Method, string Route, string Body)> Calls { get; } = new();
        public Exception? ThrowOnExecute { get; set; }
        public string CurrentAccessToken => "fake";

        public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string? body,
            Dictionary<string, List<string>>? customHeaders, string? contentType = null, CancellationToken cancellationToken = default)
        {
            if (ThrowOnExecute != null)
                throw ThrowOnExecute;
            Calls.Add((method, queryString, body ?? ""));
            return new HttpResponseMessage(HttpStatusCode.NoContent) { Content = new StringContent("") };
        }

        public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string? body,
            Dictionary<string, List<string>>? customHeaders, string? contentType = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));
    }
}
