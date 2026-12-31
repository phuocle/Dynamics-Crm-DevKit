#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
[DoNotParallelize]
public sealed class PolymorphicPrefixAndNonSolutionAwareTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static JsonElement Data(CallToolResult result)
    {
        Assert.IsTrue(result.StructuredContent.HasValue, "Expected StructuredContent on CallToolResult.");
        return result.StructuredContent!.Value;
    }

    private static EntityMetadata MakeEntityMeta(string logicalName, int objectTypeCode, bool autoAccess = false, params AttributeMetadata[] attributes)
    {
        var m = new EntityMetadata { LogicalName = logicalName, AutoCreateAccessTeams = autoAccess };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(m, (int?)objectTypeCode);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(m, attributes);
        return m;
    }

    private static Entity MakeUnmanagedSolution(Guid id, string uniqueName, string prefix)
    {
        var s = new Entity("solution", id)
        {
            ["uniquename"] = uniqueName,
            ["friendlyname"] = uniqueName,
            ["ismanaged"] = false,
            ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
        };
        s["pub.customizationprefix"] = new AliasedValue("publisher", "customizationprefix", prefix);
        return s;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Issue 1: Polymorphic lookup relationship names — no double publisher prefix
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void BuildPolymorphicRelationshipName_AvoidsDoublePrefix_ForCustomTables_AndPrependsForSystemTables()
    {
        // Custom tables with matching prefix (case-insensitive) -> do NOT prepend prefix again
        Assert.AreEqual(
            "abiz_document_abiz_union_activity_abiz_reference_record_id",
            ManageRelationshipTool.BuildPolymorphicRelationshipName("abiz", "abiz_document", "abiz_union_activity", "abiz_reference_record_id"));
        Assert.AreEqual(
            "abiz_union_fee_abiz_union_activity_abiz_reference_record_id",
            ManageRelationshipTool.BuildPolymorphicRelationshipName("abiz", "abiz_union_fee", "abiz_union_activity", "abiz_reference_record_id"));
        Assert.AreEqual(
            "ABIZ_document_abiz_union_activity_abiz_reference_record_id",
            ManageRelationshipTool.BuildPolymorphicRelationshipName("abiz", "ABIZ_document", "abiz_union_activity", "abiz_reference_record_id"));

        // System tables -> prepend publisher prefix
        Assert.AreEqual(
            "abiz_account_abiz_union_activity_abiz_reference_record_id",
            ManageRelationshipTool.BuildPolymorphicRelationshipName("abiz", "account", "abiz_union_activity", "abiz_reference_record_id"));
        Assert.AreEqual(
            "abiz_contact_abiz_union_activity_abiz_reference_record_id",
            ManageRelationshipTool.BuildPolymorphicRelationshipName("abiz", "contact", "abiz_union_activity", "abiz_reference_record_id"));

        // Custom table from a different publisher -> prepend current publisher prefix
        Assert.AreEqual(
            "abiz_other_document_abiz_union_activity_abiz_reference_record_id",
            ManageRelationshipTool.BuildPolymorphicRelationshipName("abiz", "other_document", "abiz_union_activity", "abiz_reference_record_id"));
    }

    [TestMethod]
    public void ManageColumn_CreatePolymorphicLookup_AvoidsDoublePrefix_ForCustomAndPreservesPrefixForSystemTargets()
    {
        var previousWaitScale = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        try
        {
            var fake = new FakeSdkClient();
            var solutionId = Guid.NewGuid();
            OrganizationRequest? capturedPolyRequest = null;

            var entities = new[]
            {
                MakeEntityMeta("abiz_union_activity", 10100),
                MakeEntityMeta("abiz_document", 10101),
                MakeEntityMeta("abiz_union_fee", 10102),
                MakeEntityMeta("account", 1),
                MakeEntityMeta("contact", 2)
            };

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                    return new EntityCollection(new List<Entity> { MakeUnmanagedSolution(solutionId, "abiz_union_hub", "abiz") });
                if (q is QueryExpression qeOrg && qeOrg.EntityName == "organization")
                    return new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } });
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is RetrieveRequest rr)
                {
                    var r = new RetrieveResponse();
                    r.Results["Entity"] = new Entity(rr.Target.LogicalName, rr.Target.Id) { ["customizationprefix"] = "abiz" };
                    return r;
                }
                if (req is RetrieveAllEntitiesRequest)
                {
                    var r = new RetrieveAllEntitiesResponse();
                    r.Results["EntityMetadata"] = entities;
                    return r;
                }
                if (req is RetrieveEntityRequest re)
                {
                    var r = new RetrieveEntityResponse();
                    r.Results["EntityMetadata"] = entities.First(e => string.Equals(e.LogicalName, re.LogicalName, StringComparison.OrdinalIgnoreCase));
                    return r;
                }
                if (req.RequestName == "CreatePolymorphicLookupAttribute")
                {
                    capturedPolyRequest = req;
                    var r = new OrganizationResponse();
                    r.Results["AttributeId"] = Guid.NewGuid();
                    return r;
                }
                return new OrganizationResponse();
            };

            var bundle = MakeBundle(fake);
            var tool = new ManageColumnTool(
                fake.Client,
                new McpDryRunOptions { DryRun = false },
                bundle.Context,
                null);

            var result = tool.manage_column(
                entity_name: "abiz_union_activity",
                attribute_type: "lookup",
                display_name: "Reference Record",
                schema_name: "abiz_reference_record_id",
                lookup_target: "abiz_document,abiz_union_fee,account,contact",
                solution_name: "abiz_union_hub");

            Assert.IsFalse(result.IsError == true, Text(result));
            Assert.IsNotNull(capturedPolyRequest, "Expected CreatePolymorphicLookupAttribute request to be executed.");

            var rels = (OneToManyRelationshipMetadata[])capturedPolyRequest!["OneToManyRelationships"];
            CollectionAssert.AreEqual(
                new[]
                {
                    "abiz_document_abiz_union_activity_abiz_reference_record_id",
                    "abiz_union_fee_abiz_union_activity_abiz_reference_record_id",
                    "abiz_account_abiz_union_activity_abiz_reference_record_id",
                    "abiz_contact_abiz_union_activity_abiz_reference_record_id"
                },
                rels.Select(r => r.SchemaName).ToArray());
        }
        finally
        {
            MetadataOperationWaitHelper.WaitScalePercent = previousWaitScale;
        }
    }

    [TestMethod]
    public void ManageRelationship_AddTarget_AvoidsDoublePrefix_ForCustomAndPrependsForSystemTarget()
    {
        var fake = new FakeSdkClient();
        var solutionId = Guid.NewGuid();
        var capturedRelNames = new List<string>();

        var lookupAttr = new LookupAttributeMetadata
        {
            LogicalName = "abiz_reference_record_id",
            SchemaName = "abiz_reference_record_id",
            DisplayName = new Label("Reference Record", 1033),
            Targets = new[] { "abiz_document" }
        };
        typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.IsCustomAttribute))!
            .SetValue(lookupAttr, (bool?)true);

        var entities = new[]
        {
            MakeEntityMeta("abiz_union_activity", 10100, attributes: lookupAttr),
            MakeEntityMeta("abiz_document", 10101),
            MakeEntityMeta("abiz_union_fee", 10102),
            MakeEntityMeta("account", 1)
        };

        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe && qe.EntityName == "solution")
                return new EntityCollection(new List<Entity> { MakeUnmanagedSolution(solutionId, "abiz_union_hub", "abiz") });
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is RetrieveRequest rr)
            {
                var r = new RetrieveResponse();
                r.Results["Entity"] = new Entity(rr.Target.LogicalName, rr.Target.Id) { ["customizationprefix"] = "abiz" };
                return r;
            }
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = entities;
                return r;
            }
            if (req is RetrieveEntityRequest re)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = entities.First(e => string.Equals(e.LogicalName, re.LogicalName, StringComparison.OrdinalIgnoreCase));
                return r;
            }
            if (req is RetrieveAttributeRequest)
            {
                var r = new RetrieveAttributeResponse();
                r.Results["AttributeMetadata"] = lookupAttr;
                return r;
            }
            if (req is CreateOneToManyRequest createReq)
            {
                capturedRelNames.Add(createReq.OneToManyRelationship.SchemaName);
                var r = new CreateOneToManyResponse();
                r.Results["RelationshipId"] = Guid.NewGuid();
                r.Results["AttributeId"] = Guid.NewGuid();
                return r;
            }
            return new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);
        var tool = new ManageRelationshipTool(
            fake.Client,
            new McpDryRunOptions { DryRun = false },
            bundle.Context);

        var customRes = tool.manage_relationship(
            action: "add_target",
            entity_name: "abiz_union_activity",
            attribute_name: "abiz_reference_record_id",
            referenced_entity: "abiz_union_fee",
            solution_name: "abiz_union_hub");
        Assert.IsFalse(customRes.IsError == true, Text(customRes));

        var systemRes = tool.manage_relationship(
            action: "add_target",
            entity_name: "abiz_union_activity",
            attribute_name: "abiz_reference_record_id",
            referenced_entity: "account",
            solution_name: "abiz_union_hub");
        Assert.IsFalse(systemRes.IsError == true, Text(systemRes));

        CollectionAssert.AreEqual(
            new[]
            {
                "abiz_union_fee_abiz_union_activity_abiz_reference_record_id",
                "abiz_account_abiz_union_activity_abiz_reference_record_id"
            },
            capturedRelNames);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Issue 2: Non-solution-aware notices for team_template, duplicate_rule, and add_component
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task TeamTemplateCreate_WithSolutionName_SurfacesIsAddToSolutionFalseAndHint()
    {
        var fake = new FakeSdkClient();
        var docMeta = MakeEntityMeta("abiz_document", 10101, autoAccess: true);
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { docMeta };
                return r;
            }
            if (req is RetrieveEntityRequest)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = docMeta;
                return r;
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnCreate = _ => Guid.NewGuid();

        var bundle = MakeBundle(fake);

        // With solution_name -> includes isAddToSolution=false, addToSolutionWarning, and [Hint]
        var withSol = await TeamTemplateOperations.RunAsync(
            bundle,
            "create",
            "abiz_document",
            "Document Reviewers",
            P("""{"access_rights":["Read","Write","Append","AppendTo"]}"""),
            null,
            CancellationToken.None,
            solutionName: "abiz_union_hub");

        Assert.IsFalse(withSol.IsError == true, Text(withSol));
        var withSolData = Data(withSol);
        Assert.IsFalse(withSolData.GetProperty("isAddToSolution").GetBoolean());
        Assert.AreEqual("abiz_union_hub", withSolData.GetProperty("solutionName").GetString());
        var warning = withSolData.GetProperty("addToSolutionWarning").GetString() ?? "";
        StringAssert.Contains(warning, "teamtemplate");
        StringAssert.Contains(warning, "not solution-aware");
        StringAssert.Contains(warning, "CMT");
        StringAssert.Contains(Text(withSol), "[Hint]");
        StringAssert.Contains(Text(withSol), "abiz_union_hub");

        // Without solution_name -> keeps existing response shape without isAddToSolution
        var withoutSol = await TeamTemplateOperations.RunAsync(
            bundle,
            "create",
            "abiz_document",
            "Document Reviewers NoSol",
            P("""{"access_rights":["Read"]}"""),
            null,
            CancellationToken.None);

        Assert.IsFalse(withoutSol.IsError == true, Text(withoutSol));
        var withoutSolData = Data(withoutSol);
        Assert.IsFalse(withoutSolData.TryGetProperty("isAddToSolution", out _));
        Assert.IsFalse(Text(withoutSol).Contains("[Hint]", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task DuplicateRuleCreate_WithSolutionName_SurfacesIsAddToSolutionFalseAndHint()
    {
        var fake = new FakeSdkClient();
        var bankMeta = MakeEntityMeta("abiz_bank", 10103, attributes: new StringAttributeMetadata { LogicalName = "abiz_account_number" });
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { bankMeta };
                return r;
            }
            if (req is RetrieveEntityRequest)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = bankMeta;
                return r;
            }
            return new OrganizationResponse();
        };
        fake.OnCreate = _ => Guid.NewGuid();

        var bundle = MakeBundle(fake);
        var payload = P("""{"conditions":[{"base_attribute":"abiz_account_number","operator":"exact_match"}]}""");

        // With solution_name -> includes isAddToSolution=false, addToSolutionWarning, and combined [Hint]
        var withSol = await DuplicateRuleOperations.RunAsync(
            bundle,
            "create",
            null,
            "Union Hub - Duplicate Bank Account",
            "abiz_bank",
            payload,
            null,
            CancellationToken.None,
            solutionName: "abiz_union_hub");

        Assert.IsFalse(withSol.IsError == true, Text(withSol));
        var withSolData = Data(withSol);
        Assert.IsFalse(withSolData.GetProperty("isAddToSolution").GetBoolean());
        Assert.AreEqual("abiz_union_hub", withSolData.GetProperty("solutionName").GetString());
        var warning = withSolData.GetProperty("addToSolutionWarning").GetString() ?? "";
        StringAssert.Contains(warning, "duplicaterule");
        StringAssert.Contains(warning, "not solution-aware");
        StringAssert.Contains(warning, "CMT");
        var text = Text(withSol);
        StringAssert.Contains(text, "[Hint]");
        StringAssert.Contains(text, "abiz_union_hub");
        StringAssert.Contains(text, "action='publish'");

        // Without solution_name -> keeps existing response shape without isAddToSolution
        var withoutSol = await DuplicateRuleOperations.RunAsync(
            bundle,
            "create",
            null,
            "Union Hub - Duplicate Bank Account 2",
            "abiz_bank",
            payload,
            null,
            CancellationToken.None);

        Assert.IsFalse(withoutSol.IsError == true, Text(withoutSol));
        var withoutSolData = Data(withoutSol);
        Assert.IsFalse(withoutSolData.TryGetProperty("isAddToSolution", out _));
        StringAssert.Contains(Text(withoutSol), "action='publish'");
    }

    [TestMethod]
    public async Task SolutionAddComponent_NonSolutionAwareComponentType44_ReturnsClearHint()
    {
        var fake = new FakeSdkClient();
        var solutionId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();

        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe && qe.EntityName == "solution")
                return new EntityCollection(new List<Entity> { MakeUnmanagedSolution(solutionId, "abiz_union_hub", "abiz") });
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is AddSolutionComponentRequest addReq)
                throw new InvalidOperationException($"Invalid component type provided {addReq.ComponentType}");
            return new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);
        var result = await SolutionManagement.RunAsync(
            bundle,
            "add_component",
            "abiz_union_hub",
            P($$"""{"component_id":"{{ruleId:D}}","component_type":44,"do_not_include_subcomponents":false}"""),
            () => Task.FromResult<string?>(null),
            null,
            CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        var text = Text(result);
        StringAssert.Contains(text, $"Failed to add component {ruleId:D} (type 44) to solution 'abiz_union_hub': Invalid component type provided 44");
        StringAssert.Contains(text, "[Hint]");
        StringAssert.Contains(text, "not a solution-aware component");
        StringAssert.Contains(text, "AddSolutionComponent");
        StringAssert.Contains(text, "CMT");

        var data = Data(result);
        var hint = data.GetProperty("hint").GetString() ?? "";
        StringAssert.Contains(hint, "Component type 44");
        StringAssert.Contains(hint, "Duplicate Rule");

        // Generic non-solution-aware type with "Invalid component type provided" also gets hint
        var genericHint = SolutionManagement.BuildAddComponentFailureHint(999, "Invalid component type provided 999");
        Assert.IsNotNull(genericHint);
        StringAssert.Contains(genericHint!, "not a solution-aware component");

        // Unrelated failure for a valid component type does not produce a non-solution-aware hint
        Assert.IsNull(SolutionManagement.BuildAddComponentFailureHint(1, "Entity not found"));
    }
}
