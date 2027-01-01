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
using System.IO;
using System.Reflection;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.ToolCommands;

/// <summary>
/// DEVKIT-PROMPT-001 (L225.1 / L565.1) CLI regression tests for 'devkit tool doc' (TaskDocumentGenerator):
/// - Verifies GetSourceType mapping for null, 0, 1 (Calculated), 2 (Rollup), 3 (Power-Fx), 4 (AI Prompt), and unknown values.
/// - Verifies SourceType=4 (new_summary) renders 'AI Prompt' in Markdown with two columns (one in solution, one outside solution),
///   strictly 0 writes, even when prompt definition writes are unavailable.
/// </summary>
[TestClass]
public sealed class TaskDocumentGeneratorDslTests_Step8A
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-cli-docgen-prompt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    private static void SetProp(object target, string name, object? value) =>
        target.GetType().GetProperty(name)!.SetValue(target, value);

    private static string InvokeGetSourceType(int? sourceType)
    {
        var method = typeof(TaskDocumentGenerator).GetMethod("GetSourceType", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.IsNotNull(method, "TaskDocumentGenerator.GetSourceType(int?) method not found.");
        return (string)method.Invoke(null, new object?[] { sourceType })!;
    }

    [TestMethod]
    public void GetSourceType_MapsNullSimpleCalculatedRollupPowerFxAiPromptAndUnknown()
    {
        Assert.AreEqual("```Simple```", InvokeGetSourceType(null));
        Assert.AreEqual("```Simple```", InvokeGetSourceType(0));
        Assert.AreEqual("```Calculated```", InvokeGetSourceType(1));
        Assert.AreEqual("```Rollup```", InvokeGetSourceType(2));
        Assert.AreEqual("```Power-Fx```", InvokeGetSourceType(3));
        Assert.AreEqual("```AI Prompt```", InvokeGetSourceType(4));
        Assert.AreEqual("```Simple```", InvokeGetSourceType(-1));
        Assert.AreEqual("```Simple```", InvokeGetSourceType(99));
    }

    [TestMethod]
    public void Run_PromptColumnSourceType4_RendersAiPromptInMarkdown_AndFiltersBySolutionSubcomponents()
    {
        var inSolutionPromptId = Guid.Parse("11111111-aaaa-bbbb-cccc-000000000001");
        var outsideSolutionPromptId = Guid.Parse("22222222-aaaa-bbbb-cccc-000000000002");
        var nameAttrId = Guid.Parse("33333333-aaaa-bbbb-cccc-000000000003");

        var nameCol = TestMetadata.String("name", "Account Name");
        nameCol.MetadataId = nameAttrId;
        SetProp(nameCol, nameof(AttributeMetadata.IsCustomAttribute), (bool?)false);
        SetProp(nameCol, nameof(AttributeMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        SetProp(nameCol, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));

        // Column 1 (IN solution): SourceType=4 AI Prompt
        var inSolutionPrompt = TestMetadata.String("new_summary", "AI Summary");
        inSolutionPrompt.SchemaName = "new_Summary";
        inSolutionPrompt.MetadataId = inSolutionPromptId;
        inSolutionPrompt.SourceType = 4;
        SetProp(inSolutionPrompt, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProp(inSolutionPrompt, nameof(AttributeMetadata.CreatedOn), (DateTime?)new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        SetProp(inSolutionPrompt, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 2, 10, 0, 0, DateTimeKind.Utc));
        new FormulaColumnSpec(4, "Summarize account details from {name}", "prompt").Apply(inSolutionPrompt);

        // Column 2 (OUTSIDE solution): SourceType=4 AI Prompt
        var outsideSolutionPrompt = TestMetadata.String("new_outside_prompt", "Outside AI Prompt");
        outsideSolutionPrompt.SchemaName = "new_OutsidePrompt";
        outsideSolutionPrompt.MetadataId = outsideSolutionPromptId;
        outsideSolutionPrompt.SourceType = 4;
        SetProp(outsideSolutionPrompt, nameof(AttributeMetadata.IsCustomAttribute), (bool?)true);
        SetProp(outsideSolutionPrompt, nameof(AttributeMetadata.CreatedOn), (DateTime?)new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc));
        SetProp(outsideSolutionPrompt, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 3, 10, 0, 0, DateTimeKind.Utc));
        new FormulaColumnSpec(4, "External prompt not in solution", "prompt").Apply(outsideSolutionPrompt);

        var account = TestMetadata.Entity("account", "Account", nameCol, inSolutionPrompt, outsideSolutionPrompt);
        SetProp(account, nameof(EntityMetadata.PrimaryIdAttribute), "accountid");
        SetProp(account, nameof(EntityMetadata.PrimaryNameAttribute), "name");
        SetProp(account, nameof(EntityMetadata.DisplayCollectionName), TestMetadata.Lbl("Accounts"));
        SetProp(account, nameof(EntityMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        SetProp(account, nameof(EntityMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 3, 10, 0, 0, DateTimeKind.Utc));
        SetProp(account, nameof(EntityMetadata.OwnershipType), (OwnershipTypes?)OwnershipTypes.UserOwned);
        SetProp(account, nameof(EntityMetadata.Keys), Array.Empty<EntityKeyMetadata>());
        SetProp(account, nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        SetProp(account, nameof(EntityMetadata.ManyToOneRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        SetProp(account, nameof(EntityMetadata.ManyToManyRelationships), Array.Empty<ManyToManyRelationshipMetadata>());

        var writeCount = 0;
        using var fake = new FakeSdkClient();
        fake.OnCreate = _ => { writeCount++; throw new AssertFailedException("devkit tool doc must perform 0 writes."); };
        fake.OnUpdate = _ => { writeCount++; throw new AssertFailedException("devkit tool doc must perform 0 writes."); };
        fake.OnDelete = (_, _) => { writeCount++; throw new AssertFailedException("devkit tool doc must perform 0 writes."); };

        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { account } } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        fake.OnRetrieveMultiple = query =>
        {
            var fetch = ((FetchExpression)query).Query;
            // Entity in solution with rootcomponentbehavior=1 (subcomponents only)
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("entityid"))
            {
                var e = new Entity("solutioncomponent");
                e["entity.name"] = new AliasedValue("entity", "name", "account");
                e["rootcomponentbehavior"] = new OptionSetValue(1);
                return new EntityCollection(new[] { e });
            }
            // Subcomponents: include only new_summary (inSolutionPromptId) and name (nameAttrId), NOT new_outside_prompt
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("componenttype"))
            {
                var attrInSolution = new Entity("solutioncomponent")
                {
                    ["componenttype"] = new OptionSetValue(2),
                    ["objectid"] = inSolutionPromptId
                };
                var sysAttrInSolution = new Entity("solutioncomponent")
                {
                    ["componenttype"] = new OptionSetValue(2),
                    ["objectid"] = nameAttrId
                };
                return new EntityCollection(new[] { attrInSolution, sysAttrInSolution });
            }
            return new EntityCollection();
        };

        TaskDocumentGenerator.Run(fake.Client, _tempDir, "PromptSolution", "+7");

        Assert.AreEqual(0, writeCount, "devkit tool doc must be strictly read-only.");

        var accountMdPath = Path.Combine(_tempDir, "account.md");
        Assert.IsTrue(File.Exists(accountMdPath), "Expected account.md to be generated.");
        var md = File.ReadAllText(accountMdPath);

        // In-solution AI Prompt column is documented with ```AI Prompt```
        StringAssert.Contains(md, "new_summary");
        StringAssert.Contains(md, "```AI Prompt```");

        // Outside-solution AI Prompt column is excluded by solution subcomponent scope
        Assert.IsFalse(md.Contains("new_outside_prompt", StringComparison.OrdinalIgnoreCase),
            "Column outside the solution must not appear when entity uses subcomponents-only scope.");
    }
}
