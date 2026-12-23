#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

/// <summary>
/// Proves Boolean and OptionSet display-name resolution across all 4 read-only DSL pipelines:
/// Business Rules (ruleText), Calculated Columns (formulaText), Rollup Columns (formulaText),
/// and Power Fx Columns (formulaText), including duplicate display-name disambiguation
/// ("Category_A [100000099]") vs unique display names ("Category_B").
/// </summary>
[TestClass]
public sealed class DslOptionAndBooleanLabelTests
{
    private static readonly Assembly TestAssembly = typeof(DslOptionAndBooleanLabelTests).Assembly;

    private static string ReadResource(string fullName)
    {
        using var stream = TestAssembly.GetManifestResourceStream(fullName);
        Assert.IsNotNull(stream, $"Missing embedded resource '{fullName}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n").Trim();

    private static BooleanAttributeMetadata BooleanWithLabels(string logicalName, string trueLabel, string falseLabel)
    {
        var attr = TestMetadata.Boolean(logicalName, logicalName);
        attr.OptionSet = new BooleanOptionSetMetadata(
            new OptionMetadata { Value = 1, Label = TestMetadata.Lbl(trueLabel) },
            new OptionMetadata { Value = 0, Label = TestMetadata.Lbl(falseLabel) });
        return attr;
    }

    private static PicklistAttributeMetadata PicklistWithOptions(string logicalName, string? optionSetName, params (int Value, string Label)[] options)
    {
        var attr = TestMetadata.Picklist(logicalName, logicalName, options);
        if (!string.IsNullOrWhiteSpace(optionSetName))
            attr.OptionSet.Name = optionSetName;
        return attr;
    }

    private static StateAttributeMetadata StateWithOptions(params (int Value, string Label)[] options)
    {
        var attr = new StateAttributeMetadata
        {
            LogicalName = "statecode",
            SchemaName = "StateCode",
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection(
                options.Select(o => new OptionMetadata { Value = o.Value, Label = TestMetadata.Lbl(o.Label) }).ToList()))
        };
        return attr;
    }

    private static AttributeMetadata CreateFormulaAttribute(
        string logicalName,
        int sourceType,
        string rawFormula,
        AttributeMetadata attr)
    {
        attr.LogicalName = logicalName;
        attr.SchemaName = logicalName;
        attr.DisplayName = TestMetadata.Lbl(logicalName);
        new FormulaColumnSpec(sourceType, rawFormula, sourceType switch { 1 => "calculated", 2 => "rollup", _ => "powerfx" }).Apply(attr);
        return attr;
    }

    private static async Task<Dictionary<string, JsonElement>> RunGetTablesFullAsync(params EntityMetadata[] entities)
    {
        var byLogicalName = entities.ToDictionary(e => e.LogicalName, StringComparer.OrdinalIgnoreCase);
        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = entities } },
            RetrieveEntityRequest req when byLogicalName.TryGetValue(req.LogicalName, out var found) =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = found } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        var tool = new GetTablesTool(new MetadataService(fake.Client));
        var result = await tool.get_tables(entity_name: entities[0].LogicalName, detail_level: "full", include_relationships: false);
        Assert.IsFalse(result.IsError == true, result.GetText());

        using var doc = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
        return doc.RootElement.GetProperty("table").GetProperty("attributes").EnumerateArray()
            .ToDictionary(a => a.GetProperty("logicalName").GetString()!, a => a.Clone(), StringComparer.OrdinalIgnoreCase);
    }

    // ──────────────────────────────────────────────
    // 1. DslOptionLabelResolver core rules
    // ──────────────────────────────────────────────

    [TestMethod]
    public void Resolver_Boolean_ReturnsDisplayName_AndDisambiguatesOnlyDuplicates()
    {
        var account = TestMetadata.Entity("account", "Account",
            BooleanWithLabels("creditonhold", "Yes", "No"),
            BooleanWithLabels("v4_gender", "Male", "Female"),
            BooleanWithLabels("v4_dupbool", "Same", "Same"));

        var resolver = DslOptionLabelResolver.FromEntity(account);

        Assert.AreEqual("Yes", resolver.TryFormatAttributeValue("account", "creditonhold", "1"));
        Assert.AreEqual("No", resolver.TryFormatAttributeValue("account", "creditonhold", "0"));
        Assert.AreEqual("Yes", resolver.TryFormatAttributeValue("account", "creditonhold", "true"));
        Assert.AreEqual("No", resolver.TryFormatAttributeValue("account", "creditonhold", "false"));
        Assert.AreEqual("Yes", resolver.TryFormatAttributeValue("account", "creditonhold", "\"1\""));

        Assert.AreEqual("Male", resolver.TryFormatAttributeValue("account", "v4_gender", "1"));
        Assert.AreEqual("Female", resolver.TryFormatAttributeValue("account", "v4_gender", "0"));

        Assert.AreEqual("Same [1]", resolver.TryFormatAttributeValue("account", "v4_dupbool", "1"));
        Assert.AreEqual("Same [0]", resolver.TryFormatAttributeValue("account", "v4_dupbool", "0"));

        Assert.IsNull(resolver.TryFormatAttributeValue("account", "creditonhold", "not-a-bool"));
    }

    [TestMethod]
    public void Resolver_OptionSet_UniqueOmitsValue_DuplicateAppendsBracketedValue()
    {
        var account = TestMetadata.Entity("account", "Account",
            PicklistWithOptions("v4_optionset", "v4_v4_category",
                (100000000, "Category_A"),
                (100000099, "Category_A"),
                (100000001, "Category_B")));

        var resolver = DslOptionLabelResolver.FromEntity(account);

        Assert.AreEqual("Category_A [100000000]", resolver.TryFormatAttributeValue("account", "v4_optionset", "100000000"));
        Assert.AreEqual("Category_A [100000099]", resolver.TryFormatAttributeValue("account", "v4_optionset", "\"100000099\""));
        Assert.AreEqual("Category_B", resolver.TryFormatAttributeValue("account", "v4_optionset", "100000001"));
        Assert.IsNull(resolver.TryFormatAttributeValue("account", "v4_optionset", "999999999"));
    }

    // ──────────────────────────────────────────────
    // 2. Business Rules DSL (ruleText)
    // ──────────────────────────────────────────────

    [TestMethod]
    public void BusinessRule_BooleanAndOptionSet_UsesDisplayNames_AndDisambiguatesDuplicateOptionLabels()
    {
        var account = TestMetadata.Entity("account", "Account",
            BooleanWithLabels("v4_boolean", "Male", "Female"),
            PicklistWithOptions("v4_optionset", "v4_v4_category",
                (100000000, "Category_A"),
                (100000099, "Category_A"),
                (100000001, "Category_B"),
                (100000003, "Category_D")));

        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveEntityRequest req when req.LogicalName == "account" =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = account } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        string RenderBr(string fixtureFile)
        {
            var xaml = ReadResource("BusinessRuleFixtures." + fixtureFile);
            var entry = new BusinessRuleDetailEntry { RuleId = Guid.NewGuid().ToString(), Name = fixtureFile, EntityName = "account" };
            BusinessRuleXamlDecompiler.Decompile(xaml, entry, fake.Client);
            Assert.AreEqual("complete", entry.XamlParseStatus);
            return NormalizeNewlines(BusinessRuleTextRenderer.Render(entry.Steps));
        }

        // Boolean = 1 -> Male
        Assert.AreEqual(
            "IF account.v4_boolean = Male\n  SHOW v4_memo\nELSE\n  HIDE v4_memo",
            RenderBr("DKBR-A02_Visibility.xml"));

        // Boolean = 0 -> Female
        Assert.AreEqual(
            "IF account.v4_boolean = Female\n  CLEAR account.v4_memo\n  CLEAR account.v4_lookup\n  CLEAR account.v4_datetime",
            RenderBr("DKBR-A08_Clear_Value.xml"));

        // Duplicate OptionSet (100000000 -> Category_A [100000000]) vs unique (100000001 -> Category_B)
        Assert.AreEqual(
            "IF account.v4_optionset = Category_A [100000000]\n  SET account.v4_string TO \"A\"\nELSE IF account.v4_optionset = Category_B\n  SET account.v4_string TO \"B\"\nELSE\n  SET account.v4_string TO \"OTHER\"",
            RenderBr("DKBR-C01_If_ElseIf_Else.xml"));

        // SET DEFAULT actions resolve both OptionSet (unique) and Boolean
        Assert.AreEqual(
            "IF account.v4_optionset IS NULL\n  SET DEFAULT account.v4_optionset TO Category_D\n  SET DEFAULT account.v4_string TO \"New account\"\n  SET DEFAULT account.v4_boolean TO Male",
            RenderBr("DKBR-A09_Set_Default.xml"));

        // SHOW RECOMMENDATION APPLY child SET resolves Boolean, condition resolves duplicate OptionSet
        Assert.AreEqual(
            "IF account.v4_optionset = Category_A [100000000] AND account.v4_memo IS NULL\n  SHOW RECOMMENDATION ON v4_memo \"Thêm ghi chú\": \"Account Category A nên có ghi chú\"\n    APPLY:\n      SET account.v4_memo TO \"VIP account\"\n      SET account.v4_boolean TO Male",
            RenderBr("DKBR-A10_Recommendation.xml"));

        // Lookup / Customer / Owner EntityReference renders decoded quoted display name + (entity) only (never GUID or HTML entities)
        var lookupDsl = RenderBr("DKBR-B09_Customer_Image_File_AND_account_devkit_brfile_CONTAINS_DATA_d_ki_n_kh_ng_ch_n.xml");
        Assert.AreEqual(
            "IF account.devkit_brcustomer = \"Langworth, Daniel and Ruecker\" (account) AND account.devkit_brimage IS NOT NULL AND account.devkit_brcustomer = \"Abagail Keebler\" (contact)\n  SET account.devkit_brcustomer TO \"Abagail Kiehn\" (contact)",
            lookupDsl);
        Assert.IsFalse(lookupDsl.Contains("4b4d8c4a-bda2-f111-aaac-000d3a3ae456", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(lookupDsl.Contains("&#160;", StringComparison.Ordinal));
    }

    // ──────────────────────────────────────────────
    // 3. Calculated Columns DSL (formulaText via GetTablesTool)
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task CalculatedColumns_ViaGetTablesTool_ResolveBooleanOptionSetAndRelatedDisplayNames()
    {
        var calcBoolTarget = BooleanWithLabels("devkit_calc_d01_bool", "Male", "Female");
        CreateFormulaAttribute("devkit_calc_d01_bool", 1, ReadResource("CalculatedColumnFixtures.devkit_calc_d01_bool.xml"), calcBoolTarget);

        var calcChoiceTarget = PicklistWithOptions("devkit_calc_d02_choice", "v4_v4_category",
            (100000000, "Category_A"),
            (100000099, "Category_A"),
            (100000001, "Category_B"),
            (100000002, "Category_C"));
        CreateFormulaAttribute("devkit_calc_d02_choice", 1, ReadResource("CalculatedColumnFixtures.devkit_calc_d02_choice.xml"), calcChoiceTarget);

        var calcOptionCond = CreateFormulaAttribute("devkit_calc_c01_dt_add", 1,
            ReadResource("CalculatedColumnFixtures.devkit_calc_c01_dt_add.xml"), new DateTimeAttributeMetadata());

        var calcRelatedBool = CreateFormulaAttribute("devkit_calc_e01_related", 1,
            ReadResource("CalculatedColumnFixtures.devkit_calc_e01_related.xml"), new StringAttributeMetadata { MaxLength = 400 });

        var account = TestMetadata.Entity("account", "Account",
            TestMetadata.String("v4_string", "String"),
            TestMetadata.String("sic", "SIC"),
            TestMetadata.Integer("v4_integer", "Integer"),
            TestMetadata.DateTime("v4_datetime", "DateTime"),
            TestMetadata.Lookup("primarycontactid", "Primary Contact", "contact"),
            BooleanWithLabels("creditonhold", "Yes", "No"),
            PicklistWithOptions("v4_optionset", "v4_v4_category",
                (100000000, "Category_A"),
                (100000099, "Category_A"),
                (100000001, "Category_B"),
                (100000002, "Category_C"),
                (100000003, "Category_D")),
            calcBoolTarget,
            calcChoiceTarget,
            calcOptionCond,
            calcRelatedBool);

        var contact = TestMetadata.Entity("contact", "Contact",
            TestMetadata.String("emailaddress1", "Email"),
            BooleanWithLabels("donotemail", "Do Not Allow", "Allow"));

        var attrs = await RunGetTablesFullAsync(account, contact);

        // Boolean condition (Yes) + Boolean return values (Male / Female)
        Assert.AreEqual(
            "IF creditonhold = Yes AND v4_string CONTAINS \"VIP\" AND v4_string DOES NOT CONTAIN \"TEST\" AND v4_string BEGINS WITH \"A\" AND v4_string DOES NOT BEGIN WITH \"Z\" AND v4_string ENDS WITH \"9\" AND v4_string DOES NOT END WITH \"0\" AND sic DOES NOT CONTAIN DATA THEN Male\nELSE Female",
            NormalizeNewlines(attrs["devkit_calc_d01_bool"].GetProperty("formulaText").GetString()!));

        // OptionSet return values: unique omits [val], duplicate appends [val]
        Assert.AreEqual(
            "IF v4_integer >= 100 THEN Category_C\nELSE IF v4_integer >= 50 THEN Category_B\nELSE Category_A [100000000]",
            NormalizeNewlines(attrs["devkit_calc_d02_choice"].GetProperty("formulaText").GetString()!));

        // OptionSet condition values: duplicate vs unique
        Assert.AreEqual(
            "IF v4_optionset = Category_A [100000000] THEN ADDHOURS(3, NOW())\nELSE IF v4_optionset = Category_B THEN ADDDAYS(5, v4_datetime)\nELSE IF v4_optionset = Category_C THEN ADDWEEKS(2, v4_datetime)\nELSE IF v4_optionset = Category_D THEN ADDMONTHS(1, v4_datetime)\nELSE ADDYEARS(1, v4_datetime)",
            NormalizeNewlines(attrs["devkit_calc_c01_dt_add"].GetProperty("formulaText").GetString()!));

        // Related entity boolean condition (contact.donotemail = Do Not Allow)
        Assert.AreEqual(
            "IF primarycontactid.emailaddress1 CONTAINS DATA AND primarycontactid.donotemail = Do Not Allow THEN CONCAT(\"Valid: \", primarycontactid.emailaddress1)\nELSE \"No valid contact\"",
            NormalizeNewlines(attrs["devkit_calc_e01_related"].GetProperty("formulaText").GetString()!));
    }

    // ──────────────────────────────────────────────
    // 4. Rollup Columns DSL (formulaText via GetTablesTool)
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task RollupColumns_ViaGetTablesTool_ResolveSourceAndTargetBooleanAndStateDisplayNames()
    {
        var ruCount = CreateFormulaAttribute("devkit_active_contact_count_rollup", 2,
            ReadResource("RollupColumnFixtures.devkit_active_contact_count_rollup.xml"), new IntegerAttributeMetadata());
        var ruFilters = CreateFormulaAttribute("devkit_ru_c01_filters_or", 2,
            ReadResource("RollupColumnFixtures.devkit_ru_c01_filters_or.xml"), new IntegerAttributeMetadata());

        var account = TestMetadata.Entity("account", "Account",
            TestMetadata.Integer("v4_integer", "Integer"),
            BooleanWithLabels("creditonhold", "Yes", "No"),
            StateWithOptions((0, "Active"), (1, "Inactive")),
            ruCount,
            ruFilters);

        var contact = TestMetadata.Entity("contact", "Contact",
            TestMetadata.String("emailaddress1", "Email"),
            TestMetadata.Integer("numberofchildren", "Children"),
            StateWithOptions((0, "Active"), (1, "Inactive")),
            BooleanWithLabels("donotemail", "Do Not Allow", "Allow"));

        var attrs = await RunGetTablesFullAsync(account, contact);

        Assert.AreEqual(
            "COUNT(contact.contactid via contact_customer_accounts WHERE statecode = Active)",
            NormalizeNewlines(attrs["devkit_active_contact_count_rollup"].GetProperty("formulaText").GetString()!));

        Assert.AreEqual(
            "SUM(contact.numberofchildren via contact_customer_accounts [HIERARCHY account_parent_account] SOURCE WHERE creditonhold = No OR v4_integer >= 10 TARGET WHERE statecode = Active AND donotemail = Do Not Allow AND emailaddress1 CONTAINS \"@\")",
            NormalizeNewlines(attrs["devkit_ru_c01_filters_or"].GetProperty("formulaText").GetString()!));
    }

    // ──────────────────────────────────────────────
    // 5. Power Fx Columns DSL (formulaText via GetTablesTool)
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task PowerFxColumns_ViaGetTablesTool_ResolveOptionSetAndBooleanDisplayNames_PreservingStringsAndComments()
    {
        var switchFxRaw = "Switch(v4_optionset, global_v4_v4_category.'100000000', \"Tier 1\", global_v4_v4_category.'100000099', \"Tier 1 Dup\", global_v4_v4_category.'100000001', \"Tier 2\", \"Other\")";
        var boolFxRaw = "// creditonhold = true should stay in comment\nIf(v4_gender = true, \"creditonhold = true\", If(creditonhold <> false, \"Hold\", If(primarycontactid.donotemail = true, \"Blocked\", \"OK\")))";

        var fxSwitch = CreateFormulaAttribute("devkit_fx_switch", 3, switchFxRaw, new StringAttributeMetadata { MaxLength = 400 });
        var fxBool = CreateFormulaAttribute("devkit_fx_bool", 3, boolFxRaw, new StringAttributeMetadata { MaxLength = 400 });

        var account = TestMetadata.Entity("account", "Account",
            TestMetadata.Lookup("primarycontactid", "Primary Contact", "contact"),
            BooleanWithLabels("creditonhold", "Yes", "No"),
            BooleanWithLabels("v4_gender", "Male", "Female"),
            PicklistWithOptions("v4_optionset", "v4_v4_category",
                (100000000, "Category_A"),
                (100000099, "Category_A"),
                (100000001, "Category_B")),
            fxSwitch,
            fxBool);

        var contact = TestMetadata.Entity("contact", "Contact",
            BooleanWithLabels("donotemail", "Do Not Allow", "Allow"));

        var attrs = await RunGetTablesFullAsync(account, contact);

        // OptionSet: duplicates include [value], unique omits [value]
        Assert.AreEqual(
            "Switch(v4_optionset, global_v4_v4_category.'Category_A [100000000]', \"Tier 1\", global_v4_v4_category.'Category_A [100000099]', \"Tier 1 Dup\", global_v4_v4_category.'Category_B', \"Tier 2\", \"Other\")",
            NormalizeNewlines(attrs["devkit_fx_switch"].GetProperty("formulaText").GetString()!));

        // Boolean comparisons resolved (including related entity), while comment & string literal remain untouched
        Assert.AreEqual(
            "// creditonhold = true should stay in comment\nIf(v4_gender = Male, \"creditonhold = true\", If(creditonhold <> No, \"Hold\", If(primarycontactid.donotemail = Do Not Allow, \"Blocked\", \"OK\")))",
            NormalizeNewlines(attrs["devkit_fx_bool"].GetProperty("formulaText").GetString()!));
    }
}
