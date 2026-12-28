#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn;

[TestClass]
public sealed class FormulaMetadataProvidersTests
{
    private sealed class FakeOrgService : IOrganizationService
    {
        public Func<OrganizationRequest, OrganizationResponse>? OnExecute { get; set; }
        public int ExecuteCount { get; private set; }

        public Guid Create(Entity entity) => throw new NotSupportedException();
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
        public void Update(Entity entity) => throw new NotSupportedException();
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public EntityCollection RetrieveMultiple(QueryBase query) => throw new NotSupportedException();

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            ExecuteCount++;
            if (OnExecute != null) return OnExecute(request);
            throw new InvalidOperationException("Unexpected execute");
        }
    }

    private static EntityMetadata BuildRichEntityMetadata()
    {
        var meta = new EntityMetadata { LogicalName = "account" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(meta, "accountid");

        var dt = new DateTimeAttributeMetadata
        {
            LogicalName = "createdon",
            DateTimeBehavior = DateTimeBehavior.UserLocal,
            Format = DateTimeFormat.DateOnly
        };
        var lkp = new LookupAttributeMetadata
        {
            LogicalName = "primarycontactid",
            Targets = new[] { "contact", "" }
        };
        var techLabel = new Label(new LocalizedLabel("Tech", 1033), new[] { new LocalizedLabel("Tech", 1033) });
        var pick = new PicklistAttributeMetadata
        {
            LogicalName = "industrycode",
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new(techLabel, 1),
                new(null, 2)
            })
        };
        var name = new StringAttributeMetadata { LogicalName = "name" };
        var blank = new StringAttributeMetadata { LogicalName = "" };
        var calc = new DecimalAttributeMetadata { LogicalName = "calc_total" };
        typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.SourceType))!.SetValue(calc, (int?)1);

        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!
            .SetValue(meta, new AttributeMetadata[] { dt, lkp, pick, name, blank, calc });

        var relValid = new OneToManyRelationshipMetadata
        {
            SchemaName = "contact_customer_accounts",
            ReferencedEntity = "account",
            ReferencingEntity = "contact",
            ReferencingAttribute = "parentcustomerid",
            IsHierarchical = false
        };
        var relInvalid = new OneToManyRelationshipMetadata
        {
            SchemaName = "",
            ReferencingEntity = "contact",
            ReferencingAttribute = "parentcustomerid"
        };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.OneToManyRelationships))!
            .SetValue(meta, new[] { relValid, relInvalid });

        return meta;
    }

    [TestMethod]
    public void CalculatedProvider_GetEntity_CachesAndHandlesErrorsAndBlank()
    {
        var svc = new FakeOrgService
        {
            OnExecute = _ =>
            {
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = BuildRichEntityMetadata();
                return resp;
            }
        };
        var provider = new DataverseCalculatedColumnMetadataProvider(svc);

        Assert.IsNull(provider.GetEntity(""));
        Assert.IsNull(provider.GetEntity("   "));

        var first = provider.GetEntity("Account");
        var second = provider.GetEntity("account");
        Assert.IsNotNull(first);
        Assert.AreSame(first, second);
        Assert.AreEqual(1, svc.ExecuteCount);
        Assert.IsTrue(first!.Columns.ContainsKey("createdon"));
        Assert.AreEqual("UserLocal", first.Columns["createdon"].DateTimeBehavior);
        Assert.AreEqual("contact", first.Columns["primarycontactid"].LookupTargets[0]);
        Assert.AreEqual("Tech", first.Columns["industrycode"].Options[1]);
        Assert.AreEqual("2", first.Columns["industrycode"].Options[2]);
        Assert.IsFalse(first.Columns.ContainsKey(""));

        var failingSvc = new FakeOrgService { OnExecute = _ => throw new InvalidOperationException("boom") };
        var failingProvider = new DataverseCalculatedColumnMetadataProvider(failingSvc);
        Assert.IsNull(failingProvider.GetEntity("missing"));
        Assert.IsNull(failingProvider.GetEntity("missing"));
        Assert.AreEqual(1, failingSvc.ExecuteCount);
    }

    [TestMethod]
    public void RollupProvider_GetEntity_CachesBuildsRelationshipsAndHandlesErrors()
    {
        var svc = new FakeOrgService
        {
            OnExecute = _ =>
            {
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = BuildRichEntityMetadata();
                return resp;
            }
        };
        var provider = new DataverseRollupColumnMetadataProvider(svc);

        Assert.IsNull(provider.GetEntity(""));
        var first = provider.GetEntity("Account");
        var second = provider.GetEntity("account");
        Assert.IsNotNull(first);
        Assert.AreSame(first, second);
        Assert.AreEqual(1, svc.ExecuteCount);
        Assert.AreEqual("accountid", first!.PrimaryIdAttribute);
        Assert.AreEqual(1, first.OneToManyRelationships.Count);
        Assert.AreEqual("contact_customer_accounts", first.OneToManyRelationships[0].SchemaName);

        var failingSvc = new FakeOrgService { OnExecute = _ => throw new InvalidOperationException("boom") };
        var failingProvider = new DataverseRollupColumnMetadataProvider(failingSvc);
        Assert.IsNull(failingProvider.GetEntity("missing"));
        Assert.IsNull(failingProvider.GetEntity("missing"));
        Assert.AreEqual(1, failingSvc.ExecuteCount);
    }

    [TestMethod]
    public void BuildEntityMetadata_NullAttributes_ReturnsEmptyColumns()
    {
        var meta = new EntityMetadata { LogicalName = "custom" };
        var calc = DataverseCalculatedColumnMetadataProvider.BuildEntityMetadata(meta);
        Assert.AreEqual(0, calc.Columns.Count);

        var rollup = DataverseRollupColumnMetadataProvider.BuildEntityMetadata(meta);
        Assert.AreEqual("customid", rollup.PrimaryIdAttribute);
        Assert.AreEqual(0, rollup.OneToManyRelationships.Count);
    }
}
