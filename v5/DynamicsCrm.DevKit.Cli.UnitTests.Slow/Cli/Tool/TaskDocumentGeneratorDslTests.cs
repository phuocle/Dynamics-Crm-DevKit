#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.ToolCommands;

/// <summary>
/// End-to-end proof that 'devkit tool doc' (TaskDocumentGenerator) generates lossless,
/// zero-XAML Markdown documentation powered by all 4 DSL engines:
/// Business Rules (ruleText with Boolean/OptionSet/Lookup display names, zero GUIDs),
/// Calculated Columns, Rollup Columns, and Power Fx Columns, plus ERD, GlobalOptionSet,
/// and Server-Side Code merge.
/// </summary>
[TestClass]
public sealed class TaskDocumentGeneratorDslTests
{
    private static readonly Assembly TestAssembly = typeof(TaskDocumentGeneratorDslTests).Assembly;
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-cli-docgen-dsl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    private static string ReadResource(string fullName)
    {
        using var stream = TestAssembly.GetManifestResourceStream(fullName);
        Assert.IsNotNull(stream, $"Missing embedded resource '{fullName}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void SetProp(object target, string name, object? value) =>
        target.GetType().GetProperty(name)!.SetValue(target, value);

    private static BooleanAttributeMetadata MakeBool(string logicalName, string trueLabel, string falseLabel, bool isCustom = true)
    {
        var attr = TestMetadata.Boolean(logicalName, logicalName);
        attr.OptionSet = new BooleanOptionSetMetadata(
            new OptionMetadata { Value = 1, Label = TestMetadata.Lbl(trueLabel) },
            new OptionMetadata { Value = 0, Label = TestMetadata.Lbl(falseLabel) });
        SetProp(attr, nameof(AttributeMetadata.IsCustomAttribute), (bool?)isCustom);
        SetProp(attr, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        SetProp(attr, nameof(AttributeMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        return attr;
    }

    private static PicklistAttributeMetadata MakePicklist(string logicalName, string optionSetName, bool isGlobal, params (int Value, string Label)[] options)
    {
        var attr = TestMetadata.Picklist(logicalName, logicalName, options);
        attr.OptionSet.Name = optionSetName;
        attr.OptionSet.IsGlobal = isGlobal;
        SetProp(attr, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProp(attr, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        SetProp(attr, nameof(AttributeMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        return attr;
    }

    private static StateAttributeMetadata MakeState()
    {
        var attr = new StateAttributeMetadata
        {
            LogicalName = "statecode",
            SchemaName = "StateCode",
            DisplayName = TestMetadata.Lbl("Status"),
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new OptionMetadata { Value = 0, Label = TestMetadata.Lbl("Active") },
                new OptionMetadata { Value = 1, Label = TestMetadata.Lbl("Inactive") }
            })
        };
        SetProp(attr, nameof(AttributeMetadata.IsCustomAttribute), (bool?)false);
        SetProp(attr, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        return attr;
    }

    private static AttributeMetadata StampFormula(string logicalName, int sourceType, string rawFormula, AttributeMetadata attr)
    {
        attr.LogicalName = logicalName;
        attr.SchemaName = logicalName;
        attr.DisplayName = TestMetadata.Lbl(logicalName);
        SetProp(attr, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProp(attr, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        SetProp(attr, nameof(AttributeMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        new FormulaColumnSpec(sourceType, rawFormula, sourceType switch { 1 => "calculated", 2 => "rollup", _ => "powerfx" }).Apply(attr);
        return attr;
    }

    private static EntityMetadata FinalizeEntity(EntityMetadata entity)
    {
        SetProp(entity, nameof(EntityMetadata.PrimaryIdAttribute), entity.LogicalName + "id");
        SetProp(entity, nameof(EntityMetadata.PrimaryNameAttribute), "name");
        SetProp(entity, nameof(EntityMetadata.DisplayCollectionName), TestMetadata.Lbl(entity.SchemaName + "s"));
        SetProp(entity, nameof(EntityMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        SetProp(entity, nameof(EntityMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        SetProp(entity, nameof(EntityMetadata.OwnershipType), (OwnershipTypes?)OwnershipTypes.UserOwned);
        SetProp(entity, nameof(EntityMetadata.Keys), Array.Empty<EntityKeyMetadata>());
        SetProp(entity, nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        SetProp(entity, nameof(EntityMetadata.ManyToOneRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        SetProp(entity, nameof(EntityMetadata.ManyToManyRelationships), Array.Empty<ManyToManyRelationshipMetadata>());
        foreach (var a in entity.Attributes)
        {
            if (a.ModifiedOn == null)
                SetProp(a, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        }
        return entity;
    }

    [TestMethod]
    public void Run_GeneratesEntityMarkdown_WithAllFourDslEngines_AndZeroRawXaml()
    {
        // Duplicate OptionSet label at 100000000 & 100000099 ("Category_A"), unique at 100000001 ("Category_B") & 100000002 ("Category_C")
        var dupOptions = new (int, string)[]
        {
            (100000000, "Category_A"),
            (100000099, "Category_A"),
            (100000001, "Category_B"),
            (100000002, "Category_C")
        };

        var calcBool = StampFormula("devkit_calc_d01_bool", 1,
            ReadResource("CalculatedColumnFixtures.devkit_calc_d01_bool.xml"),
            MakeBool("devkit_calc_d01_bool", "Male", "Female"));

        var calcChoice = StampFormula("devkit_calc_d02_choice", 1,
            ReadResource("CalculatedColumnFixtures.devkit_calc_d02_choice.xml"),
            MakePicklist("devkit_calc_d02_choice", "v4_v4_category", isGlobal: true, dupOptions));

        var calcRelated = StampFormula("devkit_calc_e01_related", 1,
            ReadResource("CalculatedColumnFixtures.devkit_calc_e01_related.xml"),
            new StringAttributeMetadata { MaxLength = 400 });

        var rollupFilters = StampFormula("devkit_ru_c01_filters_or", 2,
            ReadResource("RollupColumnFixtures.devkit_ru_c01_filters_or.xml"),
            new IntegerAttributeMetadata());

        var fxSwitch = StampFormula("devkit_fx_switch", 3,
            "Switch(v4_optionset, global_v4_v4_category.'100000000', \"Tier 1\", global_v4_v4_category.'100000001', \"Tier 2\", If(v4_boolean = true, \"Male\", \"Other\"))",
            new StringAttributeMetadata { MaxLength = 400 });

        var account = FinalizeEntity(TestMetadata.Entity("account", "Account",
            TestMetadata.String("name", "Account Name"),
            TestMetadata.String("v4_string", "String"),
            TestMetadata.String("sic", "SIC"),
            TestMetadata.Integer("v4_integer", "Integer"),
            TestMetadata.Lookup("primarycontactid", "Primary Contact", "contact"),
            MakeBool("creditonhold", "Yes", "No", isCustom: false),
            MakeBool("v4_boolean", "Male", "Female"),
            MakePicklist("v4_optionset", "v4_v4_category", isGlobal: true, dupOptions),
            MakeState(),
            calcBool,
            calcChoice,
            calcRelated,
            rollupFilters,
            fxSwitch));

        var contact = FinalizeEntity(TestMetadata.Entity("contact", "Contact",
            TestMetadata.String("name", "Full Name"),
            TestMetadata.String("emailaddress1", "Email"),
            TestMetadata.Integer("numberofchildren", "Children"),
            MakeBool("donotemail", "Do Not Allow", "Allow", isCustom: false),
            MakeState()));

        // Wire FakeSdkClient for RetrieveAllEntities + FetchXML queries
        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { account, contact } } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        var brLookupXaml = ReadResource("BusinessRuleFixtures.DKBR-B09_Customer_Image_File_AND_account_devkit_brfile_CONTAINS_DATA_d_ki_n_kh_ng_ch_n.xml");
        var brChoiceXaml = ReadResource("BusinessRuleFixtures.DKBR-C01_If_ElseIf_Else.xml");
        var brBoolXaml = ReadResource("BusinessRuleFixtures.DKBR-A02_Visibility.xml");

        fake.OnRetrieveMultiple = query =>
        {
            var fetch = ((FetchExpression)query).Query;
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("entityid"))
            {
                var e = new Entity("solutioncomponent");
                e["entity.name"] = new AliasedValue("entity", "name", "account");
                return new EntityCollection(new[] { e });
            }
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("optionsetid"))
            {
                var e = new Entity("solutioncomponent");
                e["optionset.name"] = new AliasedValue("optionset", "name", "v4_v4_category");
                return new EntityCollection(new[] { e });
            }
            if (fetch.Contains("<entity name=\"workflow\">"))
            {
                Entity MakeBr(string name, string xaml)
                {
                    var br = new Entity("workflow", Guid.NewGuid());
                    br["name"] = name;
                    br["primaryentity"] = "account";
                    br["description"] = "Rule " + name;
                    br["xaml"] = xaml;
                    br.FormattedValues["statuscode"] = "Activated";
                    br.FormattedValues["scope"] = "All Forms";
                    return br;
                }
                return new EntityCollection(new[]
                {
                    MakeBr("BR_Bool", brBoolXaml),
                    MakeBr("BR_Choice", brChoiceXaml),
                    MakeBr("BR_Lookup", brLookupXaml)
                });
            }
            return new EntityCollection();
        };

        // Pre-populate a doc-code file to prove Server-Side Code merge still works
        File.WriteAllText(Path.Combine(_tempDir, "Contoso.Server.md"),
            "# Document Methods\r\n## Contoso.Server.Account.OnUpdate\r\n> Target Entity: `Account`\r\n| `Run` | `PostSync` | `Update` | 1 | `name` | Sync |\r\n---\r\n");

        TaskDocumentGenerator.Run(fake.Client, _tempDir, "MySolution", "+7");

        var accountMdPath = Path.Combine(_tempDir, "account.md");
        var globalOsPath = Path.Combine(_tempDir, "GlobalOptionSet.md");
        var erdPath = Path.Combine(_tempDir, "Erd.md");
        var readmePath = Path.Combine(_tempDir, "README.md");

        Assert.IsTrue(File.Exists(accountMdPath));
        Assert.IsTrue(File.Exists(globalOsPath));
        Assert.IsTrue(File.Exists(erdPath));
        Assert.IsTrue(File.Exists(readmePath));

        var md = File.ReadAllText(accountMdPath);
        var readme = File.ReadAllText(readmePath);
        var globalOs = File.ReadAllText(globalOsPath);
        var erd = File.ReadAllText(erdPath);

        // Zero raw XAML anywhere in generated doc
        Assert.IsFalse(md.Contains("<Activity", StringComparison.OrdinalIgnoreCase), "Raw XAML leaked into account.md");
        Assert.IsFalse(md.Contains("<mxswa:", StringComparison.OrdinalIgnoreCase), "Raw mxswa XAML leaked into account.md");

        // Compact 2-line Navigation Bar (all 13 sections always present) + 1-3 visible, 4-13 collapsed H2 (x)
        Assert.IsFalse(md.Contains("## Table of Contents", StringComparison.Ordinal), "Legacy 12-line TOC should be replaced by compact bar.");
        StringAssert.Contains(md, "## Quick Navigation");
        StringAssert.Contains(md, "- **Schema:** [← Home](README.md)");
        StringAssert.Contains(md, "- **UI & Logic:** [Forms (0)](#forms) · [Views (0)](#views) · [Business Rules (3)](#business-rules) · [Calculated (3)](#calculated-columns) · [Rollup (1)](#rollup-columns) · [Power Fx (1)](#power-fx-columns) · [Server Code (1)](#server-side-code)");
        Assert.IsFalse(md.Contains("This file generated by tool", StringComparison.Ordinal), "Tool banner line should be removed.");
        StringAssert.Contains(md, "Regarding ");
        Assert.IsFalse(md.Contains("Regradings", StringComparison.Ordinal));
        StringAssert.Contains(md, "```mermaid");
        Assert.IsFalse(md.Contains("<details><summary>Settings</summary>", StringComparison.Ordinal), "Settings must be always visible.");
        Assert.IsFalse(md.Contains("<details><summary>Entity Diagram</summary>", StringComparison.Ordinal), "Entity Diagram must be always visible.");
        Assert.IsFalse(md.Contains("<details><summary>Custom Columns (", StringComparison.Ordinal), "Custom Columns must be always visible.");
        StringAssert.Contains(md, "<details><summary>System Columns (");
        StringAssert.Contains(md, "<details><summary>Keys (0)</summary>");
        StringAssert.Contains(md, "<details><summary>Relationships (0)</summary>");
        StringAssert.Contains(md, "<details><summary>Forms (0)</summary>");
        StringAssert.Contains(md, "<details><summary>Views (0)</summary>");
        StringAssert.Contains(md, "Boolean<ul><li>Male [1]</li><li>Female [0]</li></ul>");

        // 4 Dedicated Logic Sections (uniform default-collapsed <details>)
        StringAssert.Contains(md, "## Business Rules");
        StringAssert.Contains(md, "<details><summary>Business Rules (3)</summary>");
        StringAssert.Contains(md, "## Calculated Columns");
        StringAssert.Contains(md, "<details><summary>Calculated Columns (3)</summary>");
        StringAssert.Contains(md, "## Rollup Columns");
        StringAssert.Contains(md, "<details><summary>Rollup Columns (1)</summary>");
        StringAssert.Contains(md, "## Power Fx Columns");
        StringAssert.Contains(md, "<details><summary>Power Fx Columns (1)</summary>");
        StringAssert.Contains(md, "<details><summary>Server-Side Code (1)</summary>");

        // 1. Calculated Columns: Boolean (Yes / Male / Female), Duplicate vs Unique OptionSet, Related entity (Do Not Allow), Dependencies, fenced ```text
        StringAssert.Contains(md, "### `devkit_calc_d01_bool`");
        StringAssert.Contains(md, "```text\r\nIF creditonhold = Yes");
        StringAssert.Contains(md, "THEN Male\r\nELSE Female");
        StringAssert.Contains(md, "IF v4_integer >= 100 THEN Category_C\r\nELSE IF v4_integer >= 50 THEN Category_B\r\nELSE Category_A [100000000]");
        StringAssert.Contains(md, "primarycontactid.donotemail = Do Not Allow");
        StringAssert.Contains(md, "🔗 `primarycontactid` (contact)");

        // 2. Rollup Columns: Hierarchy + Source Boolean + Target State/Boolean in ```text
        StringAssert.Contains(md, "### `devkit_ru_c01_filters_or`");
        StringAssert.Contains(md, "```text\r\nSUM(contact.numberofchildren via contact_customer_accounts [HIERARCHY account_parent_account] SOURCE WHERE creditonhold = No OR v4_integer >= 10 TARGET WHERE statecode = Active AND donotemail = Do Not Allow AND emailaddress1 CONTAINS \"@\")");

        // 3. Power Fx Columns: Duplicate vs Unique OptionSet + Boolean display name in ```text
        StringAssert.Contains(md, "### `devkit_fx_switch`");
        StringAssert.Contains(md, "```text\r\nSwitch(v4_optionset, global_v4_v4_category.'Category_A [100000000]', \"Tier 1\", global_v4_v4_category.'Category_B', \"Tier 2\", If(v4_boolean = Male, \"Male\", \"Other\"))");

        // 4. Business Rules: Boolean (Male), Duplicate OptionSet (Category_A [100000000]) vs Unique (Category_B), Lookup ("Display Name" (entity), zero GUID) in ```text
        StringAssert.Contains(md, "### BR_Bool");
        StringAssert.Contains(md, "IF account.v4_boolean = Male");
        StringAssert.Contains(md, "IF account.v4_optionset = Category_A [100000000]");
        StringAssert.Contains(md, "ELSE IF account.v4_optionset = Category_B");
        StringAssert.Contains(md, "IF account.devkit_brcustomer = \"Langworth, Daniel and Ruecker\" (account) AND account.devkit_brimage IS NOT NULL AND account.devkit_brcustomer = \"Abagail Keebler\" (contact)");
        StringAssert.Contains(md, "SET account.devkit_brcustomer TO \"Abagail Kiehn\" (contact)");
        Assert.IsFalse(md.Contains("4b4d8c4a-bda2-f111-aaac-000d3a3ae456", StringComparison.OrdinalIgnoreCase), "Lookup GUID leaked into Business Rule DSL.");
        Assert.IsFalse(md.Contains("&#160;", StringComparison.Ordinal), "HTML entity leaked into Business Rule DSL.");

        // 5. README.md Index + Server-Side Code merge + GlobalOptionSet Used By + ERD GitHub Mermaid + Default Custom Icon
        Assert.IsTrue(File.Exists(Path.Combine(_tempDir, "icons", "_default_custom.svg")));
        StringAssert.Contains(md, "<img src=\"icons/_default_custom.svg\" width=\"28\" height=\"28\" alt=\"\" /> Account - Account - account — `MySolution`");
        StringAssert.Contains(readme, "# Solution Documentation — `MySolution`");
        Assert.IsFalse(readme.Contains("**Server-Side Assemblies:**", StringComparison.Ordinal), "README.md must not duplicate Quick Navigation counts in a top stats banner.");
        StringAssert.Contains(readme, "|**#**|**Entity**|**Schema**|**Type**|**Ownership**|**Custom Cols**|**BR**|**Calculated**|**Rollup**|**Power Fx**|**Forms**|**Views**|**Server Code**|");
        StringAssert.Contains(readme, "<img src=\"icons/_default_custom.svg\" width=\"18\" height=\"18\" alt=\"\" /> [Account](account.md)|`Account`|`Custom`|`User`|");
        StringAssert.Contains(readme, "**Business Rules (3):** [Account (3)](account.md#business-rules)");
        StringAssert.Contains(readme, "**Calculated Columns (3):** [Account (3)](account.md#calculated-columns)");
        StringAssert.Contains(readme, "**Rollup Columns (1):** [Account (1)](account.md#rollup-columns)");
        StringAssert.Contains(readme, "**Power Fx Columns (1):** [Account (1)](account.md#power-fx-columns)");
        StringAssert.Contains(readme, "- **Solutions:** [Entity Relationship Diagram](Erd.md) · [Global OptionSets (1)](GlobalOptionSet.md)");
        StringAssert.Contains(readme, "- **Server Code:** [Contoso.Server](Contoso.Server.md)");
        Assert.IsFalse(readme.Contains("- **Home:**", StringComparison.Ordinal), "Home page should not link to Home.");
        StringAssert.Contains(readme, "[Contoso.Server](Contoso.Server.md)");

        StringAssert.Contains(md, "From [Contoso.Server.md](Contoso.Server.md)");
        StringAssert.Contains(md, "This file modified on:");
        StringAssert.Contains(globalOs, "# Global OptionSets — `MySolution`");
        StringAssert.Contains(globalOs, "- **Home:** [Home](README.md)");
        StringAssert.Contains(globalOs, "- **Solutions:** [Entity Relationship Diagram](Erd.md) · [Global OptionSets (1)](GlobalOptionSet.md)");
        StringAssert.Contains(globalOs, "- **Server Code:** [Contoso.Server](Contoso.Server.md)");
        StringAssert.Contains(globalOs, "## v4_v4_category");
        StringAssert.Contains(globalOs, "**Used by:**");
        StringAssert.Contains(globalOs, "[account](account.md).`v4_optionset`");
        StringAssert.Contains(erd, "# Entity Relationship Diagram — `MySolution`");
        StringAssert.Contains(erd, "- **Home:** [Home](README.md)");
        StringAssert.Contains(erd, "- **Solutions:** [Entity Relationship Diagram](Erd.md) · [Global OptionSets (1)](GlobalOptionSet.md)");
        StringAssert.Contains(erd, "- **Server Code:** [Contoso.Server](Contoso.Server.md)");

        // doc-code file also receives unified navigation + solution header
        var serverDoc = File.ReadAllText(Path.Combine(_tempDir, "Contoso.Server.md"));
        StringAssert.Contains(serverDoc, "# Document Methods — `MySolution`");
        StringAssert.Contains(serverDoc, "- **Home:** [Home](README.md)");
        StringAssert.Contains(serverDoc, "- **Solutions:** [Entity Relationship Diagram](Erd.md) · [Global OptionSets (1)](GlobalOptionSet.md)");
        StringAssert.Contains(serverDoc, "- **Server Code:** [Contoso.Server](Contoso.Server.md)");
        StringAssert.Contains(erd, "```mermaid");
        StringAssert.Contains(erd, "direction LR");
        StringAssert.Contains(erd, "class Account");
        StringAssert.Contains(erd, "<<Custom · User>>");

        // 6. Verify --wiki-format azdo switches Mermaid fences to :::mermaid
        var azdoDir = Path.Combine(_tempDir, "azdo");
        TaskDocumentGenerator.Run(fake.Client, azdoDir, "MySolution", "+7", "azdo");
        StringAssert.Contains(File.ReadAllText(Path.Combine(azdoDir, "Erd.md")), ":::mermaid");
        StringAssert.Contains(File.ReadAllText(Path.Combine(azdoDir, "account.md")), ":::mermaid");
    }
}
