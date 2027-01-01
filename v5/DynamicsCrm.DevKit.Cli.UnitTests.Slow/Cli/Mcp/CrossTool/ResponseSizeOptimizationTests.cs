#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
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
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class ResponseSizeOptimizationTests
{
    private static IMcpConnectionResolver CreateResolver(FakeSdkClient fake, string envId = "PROD", bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://prod.crm.dynamics.com"));
        var bundle = new ConnectionBundle(envId, fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null,
            new DynamicsCrm.DevKit.Shared.Services.MetadataService(fake.Client));
        var resolver = A.Fake<IMcpConnectionResolver>();
        A.CallTo(() => resolver.StartupEnvId).Returns(envId);
        A.CallTo(() => resolver.ResolveAsync(A<string?>._, A<CancellationToken>._)).Returns(Task.FromResult(bundle));
        A.CallTo(() => resolver.BeginInvocation()).Returns(new NoopDisposable());
        return resolver;
    }

    private sealed class NoopDisposable : IDisposable { public void Dispose() { } }

    private static int MeasureResponseUtf8Bytes(CallToolResult result)
    {
        var textBytes = result.Content
            .OfType<TextContentBlock>()
            .Sum(b => Encoding.UTF8.GetByteCount(b.Text ?? ""));
        var structuredBytes = result.StructuredContent.HasValue
            ? Encoding.UTF8.GetByteCount(result.StructuredContent.Value.GetRawText())
            : 0;
        return Math.Max(textBytes, structuredBytes);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 1. inspect_metadata(resource='tables') — attribute filters, colors, custom relationships
    // ═══════════════════════════════════════════════════════════════════════════

    private static EntityMetadata BuildHeavySystemEntity()
    {
        var attrs = new List<AttributeMetadata>();

        // 120 OOB attributes to simulate systemuser / contact bloat
        for (var i = 0; i < 120; i++)
        {
            var oob = TestMetadata.String($"oob_field_{i:D3}", $"OOB Field {i:D3}");
            SetAttr(oob, "IsCustomAttribute", false);
            attrs.Add(oob);
        }

        // OOB emailaddress1 (customizable system column with audit + required)
        var email = TestMetadata.String("emailaddress1", "Email");
        SetAttr(email, "SchemaName", "EmailAddress1");
        SetAttr(email, "IsCustomAttribute", false);
        email.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
        email.IsAuditEnabled = new BooleanManagedProperty(true);
        attrs.Add(email);

        // OOB statecode with OptionSet colors
        var stateCode = new StateAttributeMetadata
        {
            LogicalName = "statecode",
            SchemaName = "StateCode",
            DisplayName = MkLabel("State"),
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.SystemRequired),
            IsAuditEnabled = new BooleanManagedProperty(true),
            OptionSet = new OptionSetMetadata
            {
                Options =
                {
                    new StateOptionMetadata { Value = 0, Label = MkLabel("Active"), Color = "#00FF00" },
                    new StateOptionMetadata { Value = 1, Label = MkLabel("Inactive"), Color = "#808080" }
                }
            }
        };
        SetAttr(stateCode, "IsCustomAttribute", false);
        attrs.Add(stateCode);

        // OOB statuscode with OptionSet colors
        var statusCode = new StatusAttributeMetadata
        {
            LogicalName = "statuscode",
            SchemaName = "StatusCode",
            DisplayName = MkLabel("Status"),
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.Recommended),
            IsAuditEnabled = new BooleanManagedProperty(false),
            OptionSet = new OptionSetMetadata
            {
                Options =
                {
                    new StatusOptionMetadata { Value = 1, State = 0, Label = MkLabel("Active"), Color = "#00FF00" },
                    new StatusOptionMetadata { Value = 2, State = 1, Label = MkLabel("Inactive"), Color = "#808080" }
                }
            }
        };
        SetAttr(statusCode, "IsCustomAttribute", false);
        attrs.Add(statusCode);

        // 2 custom attributes
        var customCode = TestMetadata.String("abix_code", "Employee Code");
        SetAttr(customCode, "IsCustomAttribute", true);
        customCode.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
        customCode.IsAuditEnabled = new BooleanManagedProperty(true);
        attrs.Add(customCode);

        var customPick = new PicklistAttributeMetadata
        {
            LogicalName = "abix_tier",
            SchemaName = "abix_Tier",
            DisplayName = MkLabel("Tier"),
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None),
            IsAuditEnabled = new BooleanManagedProperty(true),
            OptionSet = new OptionSetMetadata
            {
                Options =
                {
                    new OptionMetadata(MkLabel("Gold"), 100000000) { Color = "#FFD700" },
                    new OptionMetadata(MkLabel("Silver"), 100000001) { Color = "#C0C0C0" }
                }
            }
        };
        SetAttr(customPick, "IsCustomAttribute", true);
        attrs.Add(customPick);

        var meta = TestMetadata.Entity("contact", "Contact", attrs.ToArray());

        // 60 OOB 1:N relationships + 1 custom 1:N
        var oneToMany = new List<OneToManyRelationshipMetadata>();
        for (var i = 0; i < 60; i++)
        {
            var rel = new OneToManyRelationshipMetadata();
            typeof(OneToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(rel, $"contact_sys_rel_{i:D3}");
            typeof(OneToManyRelationshipMetadata).GetProperty("ReferencedEntity")!.SetValue(rel, "contact");
            typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingEntity")!.SetValue(rel, $"sys_child_{i:D3}");
            typeof(RelationshipMetadataBase).GetProperty("IsCustomRelationship")!.SetValue(rel, false);
            oneToMany.Add(rel);
        }
        var custom1N = new OneToManyRelationshipMetadata();
        typeof(OneToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(custom1N, "abix_contact_benefit");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencedEntity")!.SetValue(custom1N, "contact");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingEntity")!.SetValue(custom1N, "abix_benefit");
        typeof(RelationshipMetadataBase).GetProperty("IsCustomRelationship")!.SetValue(custom1N, true);
        oneToMany.Add(custom1N);
        typeof(EntityMetadata).GetProperty("OneToManyRelationships")!.SetValue(meta, oneToMany.ToArray());

        // 10 OOB N:1 + 1 custom N:1
        var manyToOne = new List<OneToManyRelationshipMetadata>();
        for (var i = 0; i < 10; i++)
        {
            var rel = new OneToManyRelationshipMetadata();
            typeof(OneToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(rel, $"sys_parent_{i:D2}_contact");
            typeof(OneToManyRelationshipMetadata).GetProperty("ReferencedEntity")!.SetValue(rel, $"sys_parent_{i:D2}");
            typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingEntity")!.SetValue(rel, "contact");
            typeof(RelationshipMetadataBase).GetProperty("IsCustomRelationship")!.SetValue(rel, false);
            manyToOne.Add(rel);
        }
        var customN1 = new OneToManyRelationshipMetadata();
        typeof(OneToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(customN1, "abix_org_contact");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencedEntity")!.SetValue(customN1, "abix_org");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingEntity")!.SetValue(customN1, "contact");
        typeof(RelationshipMetadataBase).GetProperty("IsCustomRelationship")!.SetValue(customN1, true);
        manyToOne.Add(customN1);
        typeof(EntityMetadata).GetProperty("ManyToOneRelationships")!.SetValue(meta, manyToOne.ToArray());

        // 2 OOB N:N + 1 custom N:N
        var oobNN = new ManyToManyRelationshipMetadata();
        typeof(ManyToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(oobNN, "contact_sys_list");
        typeof(ManyToManyRelationshipMetadata).GetProperty("Entity1LogicalName")!.SetValue(oobNN, "contact");
        typeof(ManyToManyRelationshipMetadata).GetProperty("Entity2LogicalName")!.SetValue(oobNN, "list");
        typeof(RelationshipMetadataBase).GetProperty("IsCustomRelationship")!.SetValue(oobNN, false);

        var customNN = new ManyToManyRelationshipMetadata();
        typeof(ManyToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(customNN, "abix_contact_holiday");
        typeof(ManyToManyRelationshipMetadata).GetProperty("Entity1LogicalName")!.SetValue(customNN, "contact");
        typeof(ManyToManyRelationshipMetadata).GetProperty("Entity2LogicalName")!.SetValue(customNN, "abix_holiday");
        typeof(RelationshipMetadataBase).GetProperty("IsCustomRelationship")!.SetValue(customNN, true);
        typeof(EntityMetadata).GetProperty("ManyToManyRelationships")!.SetValue(meta, new[] { oobNN, customNN });

        return meta;
    }

    private static Label MkLabel(string text)
    {
        var loc = new LocalizedLabel(text, 1033);
        return new Label(loc, new[] { loc });
    }

    private static void SetAttr(AttributeMetadata attr, string prop, object? value) =>
        typeof(AttributeMetadata).GetProperty(prop)!.SetValue(attr, value);

    private static FakeSdkClient CreateMetadataFake(EntityMetadata entity)
    {
        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entity } } },
            RetrieveEntityRequest r when string.Equals(r.LogicalName, entity.LogicalName, StringComparison.OrdinalIgnoreCase)
                => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entity } },
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };
        return fake;
    }

    [TestMethod]
    public async Task InspectMetadata_Tables_AttributeNames_ReturnsExactFilteredColumnsWithColorsAndNoRelationships()
    {
        using var fake = CreateMetadataFake(BuildHeavySystemEntity());
        var tool = new InspectMetadataTool(CreateResolver(fake));

        var res = await tool.InvokeAsync(
            resource: "tables",
            name: "contact",
            options: new JsonObject
            {
                ["attribute_names"] = new JsonArray("statecode", "statuscode", "EmailAddress1")
            });

        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        var sc = res.StructuredContent!.Value;
        var entity = sc.GetProperty("table");

        // Relationships MUST be omitted by default when attribute filter is provided
        Assert.IsFalse(entity.TryGetProperty("oneToManyRelationships", out _), "OOB 1:N relationships must not be returned by default when attribute_names is set.");
        Assert.IsFalse(entity.TryGetProperty("manyToOneRelationships", out _));
        Assert.IsFalse(entity.TryGetProperty("manyToManyRelationships", out _));

        var attrs = entity.GetProperty("attributes").EnumerateArray().ToList();
        Assert.AreEqual(3, attrs.Count);
        CollectionAssert.AreEquivalent(
            new[] { "statecode", "statuscode", "emailaddress1" },
            attrs.Select(a => a.GetProperty("logicalName").GetString()).ToArray());

        // Standard detail must include displayName, requiredLevel, isAuditEnabled, AND option colors (#RRGGBB)
        var status = attrs.Single(a => a.GetProperty("logicalName").GetString() == "statuscode");
        Assert.AreEqual("Status", status.GetProperty("displayName").GetString());
        Assert.AreEqual("Recommended", status.GetProperty("requiredLevel").GetString());
        Assert.IsFalse(status.GetProperty("isAuditEnabled").GetBoolean());
        var statusOpts = status.GetProperty("options").EnumerateArray().ToList();
        Assert.AreEqual("#00FF00", statusOpts.Single(o => o.GetProperty("value").GetInt32() == 1).GetProperty("color").GetString());
        Assert.AreEqual("#808080", statusOpts.Single(o => o.GetProperty("value").GetInt32() == 2).GetProperty("color").GetString());

        var email = attrs.Single(a => a.GetProperty("logicalName").GetString() == "emailaddress1");
        Assert.AreEqual("Required", email.GetProperty("requiredLevel").GetString());
        Assert.IsTrue(email.GetProperty("isAuditEnabled").GetBoolean());

        // Compact size check (should be ~1-2 KB instead of 150 KB+)
        var rawBytes = Encoding.UTF8.GetByteCount(sc.GetRawText());
        Assert.IsTrue(rawBytes < 4096, $"Expected filtered attribute response < 4 KB, got {rawBytes} bytes.");
    }

    [TestMethod]
    public async Task InspectMetadata_Tables_AttributeNameSingle_FiltersAndIncludesColorInStandard()
    {
        using var fake = CreateMetadataFake(BuildHeavySystemEntity());
        var tool = new InspectMetadataTool(CreateResolver(fake));

        var res = await tool.InvokeAsync(
            resource: "tables",
            name: "contact",
            detail_level: "standard",
            options: new JsonObject { ["attribute_name"] = "abix_tier" });

        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        var entity = res.StructuredContent!.Value.GetProperty("table");
        Assert.IsFalse(entity.TryGetProperty("oneToManyRelationships", out _));
        var attrs = entity.GetProperty("attributes").EnumerateArray().ToList();
        Assert.AreEqual(1, attrs.Count);
        Assert.AreEqual("abix_tier", attrs[0].GetProperty("logicalName").GetString());
        Assert.IsTrue(attrs[0].GetProperty("isAuditEnabled").GetBoolean());
        Assert.AreEqual("#FFD700", attrs[0].GetProperty("options")[0].GetProperty("color").GetString());
    }

    [TestMethod]
    public async Task InspectMetadata_Tables_CustomOnly_FiltersAttributesAndCustomRelationships()
    {
        using var fake = CreateMetadataFake(BuildHeavySystemEntity());
        var tool = new InspectMetadataTool(CreateResolver(fake));

        // 1. custom_only=true without include_relationships -> only custom attributes, NO relationships
        var resNoRel = await tool.InvokeAsync(
            resource: "tables",
            name: "contact",
            detail_level: "standard",
            options: new JsonObject { ["custom_only"] = true });

        Assert.IsFalse(resNoRel.IsError == true, resNoRel.Content[0].ToString());
        var entityNoRel = resNoRel.StructuredContent!.Value.GetProperty("table");
        var customAttrs = entityNoRel.GetProperty("attributes").EnumerateArray().ToList();
        Assert.AreEqual(2, customAttrs.Count);
        CollectionAssert.AreEquivalent(
            new[] { "abix_code", "abix_tier" },
            customAttrs.Select(a => a.GetProperty("logicalName").GetString()).ToArray());
        Assert.IsFalse(entityNoRel.TryGetProperty("oneToManyRelationships", out _));

        // 2. custom_only=true WITH include_relationships=true -> ONLY custom 1:N, N:1, N:N relationships (drops 60+ OOB)
        var resWithRel = await tool.InvokeAsync(
            resource: "tables",
            name: "contact",
            detail_level: "standard",
            options: new JsonObject
            {
                ["custom_only"] = true,
                ["include_relationships"] = true
            });

        Assert.IsFalse(resWithRel.IsError == true, resWithRel.Content[0].ToString());
        var entityWithRel = resWithRel.StructuredContent!.Value.GetProperty("table");
        var r1N = entityWithRel.GetProperty("oneToManyRelationships").EnumerateArray().ToList();
        var rN1 = entityWithRel.GetProperty("manyToOneRelationships").EnumerateArray().ToList();
        var rNN = entityWithRel.GetProperty("manyToManyRelationships").EnumerateArray().ToList();

        Assert.AreEqual(1, r1N.Count);
        Assert.AreEqual("abix_contact_benefit", r1N[0].GetProperty("schemaName").GetString());
        Assert.AreEqual(1, rN1.Count);
        Assert.AreEqual("abix_org_contact", rN1[0].GetProperty("schemaName").GetString());
        Assert.AreEqual(1, rNN.Count);
        Assert.AreEqual("abix_contact_holiday", rNN[0].GetProperty("schemaName").GetString());
    }

    [TestMethod]
    public async Task InspectMetadata_Tables_NoFilter_BackwardCompatibleIncludesAllAttributesAndRelationships()
    {
        using var fake = CreateMetadataFake(BuildHeavySystemEntity());
        var tool = new InspectMetadataTool(CreateResolver(fake));

        var res = await tool.InvokeAsync(resource: "tables", name: "contact", detail_level: "standard");
        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        var entity = res.StructuredContent!.Value.GetProperty("table");
        Assert.AreEqual(125, entity.GetProperty("attributes").GetArrayLength());
        Assert.AreEqual(61, entity.GetProperty("oneToManyRelationships").GetArrayLength());
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 2. manage_commanding(resource='ribbon', action='buttons') — filters & compact mode
    // ═══════════════════════════════════════════════════════════════════════════

    private static byte[] ZipRibbonXml(string xml)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("RibbonXml.xml");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(xml);
        }
        return ms.ToArray();
    }

    private static string BuildSampleRibbonXml(string surfacePrefix, string entityName, string groupSuffix)
    {
        var sb = new StringBuilder();
        sb.Append($"<RibbonDefinitions><RibbonDefinition><UI><Ribbon><Tabs><Tab Id=\"Mscrm.{surfacePrefix}.{entityName}.MainTab\"><Groups>");
        sb.Append($"<Group Id=\"Mscrm.{surfacePrefix}.{entityName}.{groupSuffix}\"><Controls Id=\"Mscrm.{surfacePrefix}.{entityName}.{groupSuffix}.Controls\">");

        // 20 OOB buttons including .NewRecord and .Delete
        sb.Append($"<Button Id=\"Mscrm.{surfacePrefix}.{entityName}.NewRecord\" Command=\"Mscrm.NewRecordFromForm\" LabelText=\"New\" Sequence=\"10\" SolutionUniqueName=\"System\" />");
        sb.Append($"<Button Id=\"Mscrm.{surfacePrefix}.{entityName}.Delete\" Command=\"Mscrm.DeletePrimaryRecord\" LabelText=\"Delete\" Sequence=\"20\" SolutionUniqueName=\"System\" />");
        for (var i = 0; i < 18; i++)
        {
            sb.Append($"<Button Id=\"Mscrm.{surfacePrefix}.{entityName}.OobBtn{i:D2}\" Command=\"Mscrm.OobCmd{i:D2}\" LabelText=\"OOB Action {i:D2}\" Sequence=\"{30 + i}\" SolutionUniqueName=\"System\" />");
        }

        // 1 custom button
        sb.Append($"<Button Id=\"abix.{entityName}.Approve.{surfacePrefix}\" Command=\"abix.{entityName}.Approve.Cmd\" LabelText=\"Approve Document\" Sequence=\"90\" SolutionUniqueName=\"Active\" />");

        sb.Append("</Controls></Group></Groups></Tab></Tabs></Ribbon></UI></RibbonDefinition></RibbonDefinitions>");
        return sb.ToString();
    }

    private static FakeSdkClient CreateRibbonFake(string entityName, List<RibbonLocationFilters> requestedFilters)
    {
        var fake = new FakeSdkClient();
        var meta = TestMetadata.Entity(entityName, "Document");

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { meta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            RetrieveEntityRibbonRequest r => BuildRibbonResponse(r, requestedFilters),
            _ => throw new InvalidOperationException($"Unexpected request {req.RequestName}")
        };

        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "ribbondiffs")
                {
                    // One HideCustomAction on sub_grid so custom_only includes hidden overrides too
                    return new EntityCollection([
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = $"<HideCustomAction HideActionId=\"abix.{entityName}.HideNew.SubGrid\" Location=\"Mscrm.SubGrid.{entityName}.AddNewStandard\" />"
                        }
                    ]);
                }
            }
            return new EntityCollection();
        };

        return fake;
    }

    private static RetrieveEntityRibbonResponse BuildRibbonResponse(RetrieveEntityRibbonRequest r, List<RibbonLocationFilters> requestedFilters)
    {
        requestedFilters.Add(r.RibbonLocationFilter);
        var (prefix, group) = r.RibbonLocationFilter switch
        {
            RibbonLocationFilters.Form => ("Form", "MainTab.Save"),
            RibbonLocationFilters.HomepageGrid => ("HomepageGrid", "MainTab.Actions"),
            RibbonLocationFilters.SubGrid => ("SubGrid", "MainTab.Actions"),
            _ => ("Form", "MainTab.Save")
        };
        var xml = BuildSampleRibbonXml(prefix, r.EntityName, group);
        return new RetrieveEntityRibbonResponse
        {
            Results = { ["CompressedEntityXml"] = ZipRibbonXml(xml) }
        };
    }

    [TestMethod]
    public async Task ManageCommanding_RibbonButtons_NoFilter_BackwardCompatibleReturnsAllSurfacesFullDetails()
    {
        var requestedFilters = new List<RibbonLocationFilters>();
        using var fake = CreateRibbonFake("abiz_document", requestedFilters);
        var tool = new ManageCommandingTool(CreateResolver(fake));

        var res = await tool.InvokeAsync(resource: "ribbon", action: "buttons", entity_name: "abiz_document");
        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());

        Assert.AreEqual(3, requestedFilters.Count);
        var buttons = res.StructuredContent!.Value.GetProperty("buttons").EnumerateArray().ToList();
        Assert.AreEqual(3, buttons.Count);
        var formFirst = buttons[0].GetProperty("items")[0];
        Assert.IsTrue(formFirst.TryGetProperty("sequence", out _), "Full mode must preserve sequence.");
        Assert.IsTrue(formFirst.TryGetProperty("isOob", out _), "Full mode must preserve isOob.");
        Assert.IsTrue(formFirst.TryGetProperty("origin", out _), "Full mode must preserve origin.");
        Assert.IsTrue(formFirst.TryGetProperty("group", out _), "Full mode must preserve group.");
        Assert.IsTrue(formFirst.TryGetProperty("location", out _), "Full mode must preserve location.");
    }

    [TestMethod]
    public async Task ManageCommanding_RibbonButtons_SurfaceCustomOnlyAndNameFilter_CompactAndSavesCalls()
    {
        var requestedFilters = new List<RibbonLocationFilters>();
        using var fake = CreateRibbonFake("abiz_document", requestedFilters);
        var tool = new ManageCommandingTool(CreateResolver(fake));

        // 1. surface='sub_grid' + custom_only=true -> queries ONLY SubGrid, returns custom button + hidden override in compact mode
        var resCustom = await tool.InvokeAsync(
            resource: "ribbon",
            action: "buttons",
            entity_name: "abiz_document",
            payload: new JsonObject
            {
                ["surface"] = "sub_grid",
                ["custom_only"] = true
            });

        Assert.IsFalse(resCustom.IsError == true, resCustom.Content[0].ToString());
        Assert.AreEqual(1, requestedFilters.Count, "Single-surface filter should only query that one surface.");
        Assert.AreEqual(RibbonLocationFilters.SubGrid, requestedFilters[0]);

        var surfaces = resCustom.StructuredContent!.Value.GetProperty("buttons").EnumerateArray().ToList();
        Assert.AreEqual(1, surfaces.Count);
        Assert.AreEqual("sub_grid", surfaces[0].GetProperty("surface").GetString());

        var items = surfaces[0].GetProperty("items").EnumerateArray().ToList();
        Assert.AreEqual(2, items.Count, "Expected 1 custom button + 1 hidden override (dropping all 20 OOB buttons).");
        Assert.IsTrue(items.Any(b => b.GetProperty("isCustom").GetBoolean() && b.GetProperty("id").GetString()!.Contains("Approve")));
        Assert.IsTrue(items.Any(b => b.GetProperty("isHide").GetBoolean() && b.GetProperty("id").GetString()!.Contains("AddNewStandard")));

        // Verify compact mode drops sequence, isOob, origin, group, location
        foreach (var item in items)
        {
            Assert.IsTrue(item.TryGetProperty("id", out _));
            Assert.IsTrue(item.TryGetProperty("label", out _));
            Assert.IsTrue(item.TryGetProperty("isCustom", out _));
            Assert.IsTrue(item.TryGetProperty("isHide", out _));
            Assert.IsFalse(item.TryGetProperty("sequence", out _), "Compact mode must omit sequence.");
            Assert.IsFalse(item.TryGetProperty("isOob", out _), "Compact mode must omit isOob.");
            Assert.IsFalse(item.TryGetProperty("group", out _), "Compact mode must omit group.");
            Assert.IsFalse(item.TryGetProperty("location", out _), "Compact mode must omit location.");
            Assert.IsFalse(item.TryGetProperty("origin", out _), "Compact mode must omit origin.");
        }

        // 2. name_filter='.new' (case-insensitive substring on id or label) across form surface
        requestedFilters.Clear();
        var resName = await tool.InvokeAsync(
            resource: "ribbon",
            action: "buttons",
            entity_name: "abiz_document",
            payload: new JsonObject
            {
                ["surface"] = "form",
                ["name_filter"] = ".new"
            });

        Assert.IsFalse(resName.IsError == true, resName.Content[0].ToString());
        var nameItems = resName.StructuredContent!.Value.GetProperty("buttons")[0].GetProperty("items").EnumerateArray().ToList();
        Assert.AreEqual(1, nameItems.Count);
        Assert.AreEqual("Mscrm.Form.abiz_document.NewRecord", nameItems[0].GetProperty("id").GetString());
        Assert.AreEqual("Mscrm.NewRecordFromForm", nameItems[0].GetProperty("command").GetString());

        // 3. Explicit detail_level='full' with filter keeps full properties
        var resFull = await tool.InvokeAsync(
            resource: "ribbon",
            action: "buttons",
            entity_name: "abiz_document",
            payload: new JsonObject
            {
                ["surface"] = "form",
                ["name_filter"] = "approve",
                ["detail_level"] = "full"
            });
        Assert.IsFalse(resFull.IsError == true, resFull.Content[0].ToString());
        var fullItem = resFull.StructuredContent!.Value.GetProperty("buttons")[0].GetProperty("items")[0];
        Assert.IsTrue(fullItem.TryGetProperty("sequence", out _));
        Assert.IsTrue(fullItem.TryGetProperty("origin", out _));

        // 4. Invalid surface returns error
        var resBadSurface = await tool.InvokeAsync(
            resource: "ribbon",
            action: "buttons",
            entity_name: "abiz_document",
            payload: new JsonObject { ["surface"] = "dashboard" });
        Assert.IsTrue(resBadSurface.IsError == true);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 3. File-output REA actions (rea_plugin, rea_webresource, rea_report, rea_ui, rea_pcf)
    //    must return compact inline summary <= 4 KB + savedToFiles[]
    // ═══════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task ReaPlugin_WithOutputDir_ReturnsCompactSummaryUnder4KB_AndInlineDetailOptIn()
    {
        var solId = Guid.NewGuid();
        var asmId = Guid.NewGuid();
        var miId = Guid.NewGuid();
        var types = new List<Entity>();
        var steps = new List<Entity>();
        var solComps = new List<Entity>();
        var msgId = Guid.NewGuid();
        var filterId = Guid.NewGuid();

        // 50 plugin types + 60 steps to simulate the 68 KB real-world assembly
        for (var i = 0; i < 50; i++)
        {
            var typeId = Guid.NewGuid();
            types.Add(new Entity("plugintype", typeId)
            {
                ["plugintypeid"] = typeId,
                ["typename"] = $"Contoso.Enterprise.Plugins.Handler{i:D3}VeryLongClassNameForSizeTest",
                ["friendlyname"] = $"Handler{i:D3}",
                ["isworkflowactivity"] = false
            });

            var stepCountForType = i < 10 ? 2 : 1;
            for (var s = 0; s < stepCountForType; s++)
            {
                var stepId = Guid.NewGuid();
                solComps.Add(new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = stepId });
                var step = new Entity("sdkmessageprocessingstep", stepId)
                {
                    ["sdkmessageprocessingstepid"] = stepId,
                    ["name"] = $"Contoso.Enterprise.Plugins.Handler{i:D3}: Update of abix_employee ({s})",
                    ["stage"] = new OptionSetValue(20),
                    ["mode"] = new OptionSetValue(0),
                    ["rank"] = s + 1,
                    ["filteringattributes"] = "abix_code,abix_name,abix_status,abix_department,abix_manager",
                    ["supporteddeployment"] = new OptionSetValue(0),
                    ["plugintypeid"] = new EntityReference("plugintype", typeId),
                    ["sdkmessageid"] = new EntityReference("sdkmessage", msgId),
                    ["sdkmessagefilterid"] = new EntityReference("sdkmessagefilter", filterId),
                    ["statecode"] = new OptionSetValue(0)
                };
                step["msg.name"] = new AliasedValue("sdkmessage", "name", "Update");
                step["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "abix_employee");
                steps.Add(step);
            }
        }

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "pluginassembly" && id == asmId)
            {
                return new Entity("pluginassembly", asmId)
                {
                    ["pluginassemblyid"] = asmId,
                    ["name"] = "Contoso.Enterprise.Plugins",
                    ["version"] = "1.2.3.4",
                    ["sourcetype"] = new OptionSetValue(0),
                    ["isolationmode"] = new OptionSetValue(2),
                    ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("MZ-FAKE-DLL-BYTES")),
                    ["managedidentityid"] = new EntityReference("managedidentity", miId)
                };
            }
            if (entity == "managedidentity" && id == miId)
            {
                return new Entity("managedidentity", miId)
                {
                    ["managedidentityid"] = miId,
                    ["name"] = "Contoso-Plugin-MI",
                    ["tenantid"] = Guid.NewGuid(),
                    ["applicationid"] = Guid.NewGuid()
                };
            }
            throw new InvalidOperationException($"Unexpected retrieve {entity} {id}");
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe)
            {
                return qe.EntityName switch
                {
                    "solution" => new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true }]),
                    "solutioncomponent" => new EntityCollection(solComps),
                    "plugintype" => new EntityCollection(types),
                    "sdkmessageprocessingstep" => new EntityCollection(steps),
                    _ => new EntityCollection()
                };
            }
            return new EntityCollection();
        };

        var adminTool = new ManageAdminTool(CreateResolver(fake, dryRun: true));
        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_compact_plug_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var res = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_plugin",
                target: asmId.ToString("D"),
                solution_name: "ContosoManaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["workspace_dir"] = tempRoot,
                    ["output_dir"] = "09-plugins/Contoso.Enterprise.Plugins"
                });

            Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
            var sizeBytes = MeasureResponseUtf8Bytes(res);
            Assert.IsTrue(sizeBytes <= 4096, $"Compact rea_plugin response must be <= 4 KB, got {sizeBytes} bytes.");

            var sc = res.StructuredContent!.Value;
            Assert.AreEqual("ok", sc.GetProperty("status").GetString());
            Assert.AreEqual(50, sc.GetProperty("typesCount").GetInt32());
            Assert.AreEqual(60, sc.GetProperty("stepsCount").GetInt32());
            Assert.AreEqual("Contoso-Plugin-MI", sc.GetProperty("managedIdentity").GetProperty("name").GetString());
            Assert.IsFalse(sc.TryGetProperty("Types", out _), "Compact rea_plugin must not dump full Types array inline.");
            Assert.IsFalse(sc.TryGetProperty("plan", out _), "Compact rea_plugin must not dump full plan object inline.");

            var saved = sc.GetProperty("savedToFiles").EnumerateArray().Select(e => e.GetString()!).ToList();
            Assert.IsTrue(saved.Any(p => p.EndsWith("registration-plan.json", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(saved.Any(p => p.EndsWith("REA-PLUGIN-PLAN.md", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(saved.Any(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(saved.All(File.Exists), "Every path in savedToFiles must exist on disk.");

            // inline_detail=true opts into full inline payload
            var resFull = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_plugin",
                target: asmId.ToString("D"),
                solution_name: "ContosoManaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["workspace_dir"] = tempRoot,
                    ["output_dir"] = "09-plugins/Contoso.Enterprise.Plugins",
                    ["inline_detail"] = true
                });
            Assert.IsFalse(resFull.IsError == true, resFull.Content[0].ToString());
            var scFull = resFull.StructuredContent!.Value;
            Assert.AreEqual(50, scFull.GetProperty("Types").GetArrayLength());
            Assert.IsTrue(scFull.TryGetProperty("plan", out _));
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaWebResource_And_ReaReport_ReturnCompactSummaryUnder4KB_AndInlineDetailOptIn()
    {
        var solId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var wrComps = new List<Entity>();
        var wrEntities = new List<Entity>();
        var rptComps = new List<Entity>();
        var rptEntities = new List<Entity>();

        for (var i = 0; i < 60; i++)
        {
            var wrId = Guid.NewGuid();
            wrComps.Add(new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = wrId, ["componenttype"] = new OptionSetValue(61) });
            wrEntities.Add(new Entity("webresource", wrId)
            {
                ["webresourceid"] = wrId,
                ["name"] = $"abix_/scripts/entity_{i:D3}_handler.js",
                ["displayname"] = $"Entity {i:D3} Handler Script",
                ["webresourcetype"] = new OptionSetValue(3),
                ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes($"// script {i}\nfunction onLoad() {{}}"))
            });
        }

        for (var i = 0; i < 40; i++)
        {
            var rptId = Guid.NewGuid();
            rptComps.Add(new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = rptId, ["componenttype"] = new OptionSetValue(31) });
            rptEntities.Add(new Entity("report", rptId)
            {
                ["reportid"] = rptId,
                ["name"] = $"Contoso Operational Summary Report #{i:D3}",
                ["filename"] = $"Report_{i:D3}.rdl",
                ["reporttypecode"] = new OptionSetValue(1),
                ["languagecode"] = 1033,
                ["bodytext"] = "<Report />"
            });
        }

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entity, id, _) => entity switch
        {
            "publisher" when id == pubId => new Entity("publisher", pubId) { ["customizationprefix"] = "abix" },
            _ => throw new InvalidOperationException($"Unexpected retrieve {entity} {id}")
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "solution")
                    return new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true, ["publisherid"] = new EntityReference("publisher", pubId) }]);
                if (qe.EntityName == "solutioncomponent")
                {
                    var typeCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "componenttype")?.Values.FirstOrDefault();
                    if (Equals(typeCond, 61)) return new EntityCollection(wrComps);
                    if (Equals(typeCond, 31)) return new EntityCollection(rptComps);
                    return new EntityCollection();
                }
                if (qe.EntityName == "webresource") return new EntityCollection(wrEntities);
                if (qe.EntityName == "report") return new EntityCollection(rptEntities);
            }
            return new EntityCollection();
        };

        var adminTool = new ManageAdminTool(CreateResolver(fake, dryRun: true));
        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_compact_wr_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // rea_webresource compact
            var wrRes = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_webresource",
                solution_name: "ContosoManaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["workspace_dir"] = tempRoot,
                    ["checkpoint_dir"] = ".solution-rea/ContosoManaged",
                    ["mode"] = "extract"
                });

            Assert.IsFalse(wrRes.IsError == true, wrRes.Content[0].ToString());
            var wrSize = MeasureResponseUtf8Bytes(wrRes);
            Assert.IsTrue(wrSize <= 4096, $"Compact rea_webresource response must be <= 4 KB, got {wrSize} bytes.");
            var wrSc = wrRes.StructuredContent!.Value;
            Assert.AreEqual("ok", wrSc.GetProperty("status").GetString());
            Assert.AreEqual(60, wrSc.GetProperty("TotalCount").GetInt32());
            Assert.IsFalse(wrSc.TryGetProperty("Items", out _), "Compact rea_webresource must omit Items array.");
            Assert.IsTrue(wrSc.GetProperty("savedToFiles").GetArrayLength() >= 2);

            // rea_webresource inline_detail=true
            var wrFull = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_webresource",
                solution_name: "ContosoManaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["workspace_dir"] = tempRoot,
                    ["checkpoint_dir"] = ".solution-rea/ContosoManaged",
                    ["mode"] = "plan",
                    ["inline_detail"] = true
                });
            Assert.IsFalse(wrFull.IsError == true, wrFull.Content[0].ToString());
            Assert.AreEqual(60, wrFull.StructuredContent!.Value.GetProperty("Items").GetArrayLength());

            // rea_report compact
            var rptRes = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_report",
                solution_name: "ContosoManaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["workspace_dir"] = tempRoot,
                    ["checkpoint_dir"] = ".solution-rea/ContosoManaged",
                    ["mode"] = "extract"
                });

            Assert.IsFalse(rptRes.IsError == true, rptRes.Content[0].ToString());
            var rptSize = MeasureResponseUtf8Bytes(rptRes);
            Assert.IsTrue(rptSize <= 4096, $"Compact rea_report response must be <= 4 KB, got {rptSize} bytes.");
            var rptSc = rptRes.StructuredContent!.Value;
            Assert.AreEqual("ok", rptSc.GetProperty("status").GetString());
            Assert.AreEqual(40, rptSc.GetProperty("TotalCount").GetInt32());
            Assert.IsFalse(rptSc.TryGetProperty("Items", out _), "Compact rea_report must omit Items array.");
            Assert.IsTrue(rptSc.GetProperty("savedToFiles").GetArrayLength() >= 2);

            // rea_report inline_detail=true
            var rptFull = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_report",
                solution_name: "ContosoManaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["workspace_dir"] = tempRoot,
                    ["checkpoint_dir"] = ".solution-rea/ContosoManaged",
                    ["mode"] = "plan",
                    ["inline_detail"] = true
                });
            Assert.IsFalse(rptFull.IsError == true, rptFull.Content[0].ToString());
            Assert.AreEqual(40, rptFull.StructuredContent!.Value.GetProperty("Items").GetArrayLength());
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaUi_And_ReaPcf_ReturnCompactSummaryUnder4KB_AndInlineDetailOptIn()
    {
        var solId = Guid.NewGuid();
        var pcfId = Guid.NewGuid();
        var manifestXml = """
            <manifest>
              <control namespace="Abix" constructor="SmartGrid" version="1.0.0" display-name-key="SmartGrid" description-key="SmartGrid" control-type="standard">
                <property name="value" display-name-key="Value" of-type="SingleLine.Text" usage="bound" required="true" />
                <resources><code path="index.ts" order="1" /></resources>
              </control>
            </manifest>
            """;

        var formComps = new List<Entity>();
        var formEntities = new List<Entity>();
        for (var i = 0; i < 40; i++)
        {
            var formId = Guid.NewGuid();
            formComps.Add(new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = formId, ["componenttype"] = new OptionSetValue(60) });
            formEntities.Add(new Entity("systemform", formId)
            {
                ["formid"] = formId,
                ["name"] = $"Entity {i:D2} Main Form",
                ["objecttypecode"] = $"abix_entity_{i:D2}",
                ["type"] = new OptionSetValue(2),
                ["formxml"] = "<form><tabs /></form>"
            });
        }

        using var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = Array.Empty<EntityMetadata>() } },
            _ => throw new InvalidOperationException($"Unexpected execute {req.RequestName}")
        };
        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "customcontrol" && id == pcfId)
            {
                return new Entity("customcontrol", pcfId)
                {
                    ["customcontrolid"] = pcfId,
                    ["name"] = "Abix.SmartGrid",
                    ["version"] = "1.0.0",
                    ["manifest"] = manifestXml
                };
            }
            throw new InvalidOperationException($"Unexpected retrieve {entity} {id}");
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe)
            {
                return qe.EntityName switch
                {
                    "solution" => new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true }]),
                    "solutioncomponent" => new EntityCollection(formComps),
                    "systemform" => new EntityCollection(formEntities),
                    "webresource" => new EntityCollection([
                        new Entity("webresource", Guid.NewGuid())
                        {
                            ["name"] = "/cc_Abix.SmartGrid/bundle.js",
                            ["webresourcetype"] = new OptionSetValue(3),
                            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("console.log('pcf');"))
                        }
                    ]),
                    _ => new EntityCollection()
                };
            }
            return new EntityCollection();
        };

        var adminTool = new ManageAdminTool(CreateResolver(fake, dryRun: true));
        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_compact_ui_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // rea_ui compact
            var uiRes = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_ui",
                solution_name: "ContosoManaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["workspace_dir"] = tempRoot,
                    ["checkpoint_dir"] = ".solution-rea/ContosoManaged",
                    ["mode"] = "extract"
                });

            Assert.IsFalse(uiRes.IsError == true, uiRes.Content[0].ToString());
            var uiSize = MeasureResponseUtf8Bytes(uiRes);
            Assert.IsTrue(uiSize <= 4096, $"Compact rea_ui response must be <= 4 KB, got {uiSize} bytes.");
            var uiSc = uiRes.StructuredContent!.Value;
            Assert.AreEqual("ok", uiSc.GetProperty("status").GetString());
            Assert.AreEqual(40, uiSc.GetProperty("totals").GetProperty("forms").GetInt32());
            Assert.IsFalse(uiSc.TryGetProperty("perEntitySummary", out _), "Compact rea_ui must omit perEntitySummary.");
            Assert.IsFalse(uiSc.TryGetProperty("ribbons", out _), "Compact rea_ui must omit top-level ribbons array.");
            Assert.IsTrue(uiSc.GetProperty("savedToFiles").GetArrayLength() >= 2);

            // rea_ui inline_detail=true
            var uiFull = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_ui",
                solution_name: "ContosoManaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["workspace_dir"] = tempRoot,
                    ["checkpoint_dir"] = ".solution-rea/ContosoManaged",
                    ["mode"] = "plan",
                    ["inline_detail"] = true
                });
            Assert.IsFalse(uiFull.IsError == true, uiFull.Content[0].ToString());
            Assert.AreEqual(40, uiFull.StructuredContent!.Value.GetProperty("perEntitySummary").GetArrayLength());

            // rea_pcf reverse compact
            var pcfRes = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_pcf",
                target: pcfId.ToString("D"),
                payload: new JsonObject
                {
                    ["mode"] = "reverse",
                    ["source_env"] = "PROD",
                    ["workspace_dir"] = tempRoot,
                    ["output_dir"] = "06-pcf/SmartGrid"
                });
            Assert.IsFalse(pcfRes.IsError == true, pcfRes.Content[0].ToString());
            var pcfSize = MeasureResponseUtf8Bytes(pcfRes);
            Assert.IsTrue(pcfSize <= 4096, $"Compact rea_pcf reverse response must be <= 4 KB, got {pcfSize} bytes.");
            var pcfSc = pcfRes.StructuredContent!.Value;
            Assert.AreEqual("ok", pcfSc.GetProperty("status").GetString());
            Assert.AreEqual("mode2_unbundle_and_reconstruct", pcfSc.GetProperty("recommendedStrategy").GetString());
            Assert.IsFalse(pcfSc.TryGetProperty("Analysis", out _));
            Assert.IsTrue(pcfSc.GetProperty("savedToFiles").GetArrayLength() >= 3);

            // rea_pcf extract with output_dir compact
            var pcfExtract = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_pcf",
                target: pcfId.ToString("D"),
                payload: new JsonObject
                {
                    ["mode"] = "extract",
                    ["source_env"] = "PROD",
                    ["output_dir"] = Path.Combine(tempRoot, "06-pcf-extract")
                });
            Assert.IsFalse(pcfExtract.IsError == true, pcfExtract.Content[0].ToString());
            var pcfExtSize = MeasureResponseUtf8Bytes(pcfExtract);
            Assert.IsTrue(pcfExtSize <= 4096, $"Compact rea_pcf extract response must be <= 4 KB, got {pcfExtSize} bytes.");
            Assert.AreEqual("ok", pcfExtract.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsTrue(pcfExtract.StructuredContent!.Value.GetProperty("savedToFiles").GetArrayLength() >= 1);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
