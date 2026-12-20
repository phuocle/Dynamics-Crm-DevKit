using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Diagnostics;

[TestClass]
public sealed class MissingDependencyResolverCoverageTests
{
    [TestMethod]
    public void Resolve_EmptyRows_ReturnsEmptyContextWithoutCallingService()
    {
        using var fake = new FakeSdkClient
        {
            OnExecute = _ => throw new AssertFailedException("No SDK request is expected for an empty dependency list."),
            OnRetrieveMultiple = _ => throw new AssertFailedException("No SDK query is expected for an empty dependency list.")
        };

        var context = MissingDependencyResolver.Resolve(fake.Client, Array.Empty<Entity>());

        Assert.IsNull(context.Definitions);
        Assert.AreEqual(0, context.Components.Count);
        Assert.AreEqual(0, context.BaseSolutionManaged.Count);
    }

    [TestMethod]
    public void Context_ResolvesFormattedAndKnownTypesComponentsAndBaseSolutionState()
    {
        var objectId = Guid.NewGuid();
        var solutionId = Guid.NewGuid();
        var context = new MissingDependencyContext
        {
            Components = new Dictionary<(int Type, Guid Id), ResolvedComponentInfo>
            {
                [(1, objectId)] = new ResolvedComponentInfo("Account", "account", false)
            },
            BaseSolutionManaged = new Dictionary<Guid, bool> { [solutionId] = true }
        };
        var row = new Entity("missingdependency")
        {
            ["basesolutionid"] = solutionId
        };
        row.FormattedValues["componenttype"] = "Formatted entity";

        Assert.IsNull(context.ResolveTypeName(row, "componenttype", null));
        Assert.AreEqual("Formatted entity", context.ResolveTypeName(row, "componenttype", 1));
        Assert.AreEqual("EntityDataSource", context.ResolveTypeName(new Entity("missingdependency"), "componenttype", 183));
        Assert.IsNull(context.ResolveTypeName(new Entity("missingdependency"), "componenttype", 999999));
        Assert.AreEqual("Account", context.GetComponent(1, objectId)?.DisplayName);
        Assert.IsNull(context.GetComponent(0, objectId));
        Assert.IsNull(context.GetComponent(1, Guid.Empty));
        Assert.IsTrue(context.GetBaseSolutionManaged(row, "basesolutionid"));
        Assert.IsNull(context.GetBaseSolutionManaged(new Entity("missingdependency"), "basesolutionid"));
    }

    [TestMethod]
    public void Resolve_ResolvesMetadataRelationshipsOptionSetsEntityRowsAndBaseSolutions()
    {
        var entityId = Guid.NewGuid();
        var attributeId = Guid.NewGuid();
        var oneToManyId = Guid.NewGuid();
        var manyToManyId = Guid.NewGuid();
        var optionSetId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var environmentDefinitionId = Guid.NewGuid();
        var environmentValueId = Guid.NewGuid();
        var baseSolutionId = Guid.NewGuid();

        var attribute = TestMetadata.String("new_secret", "Secret");
        TestMetadata.Set(attribute, nameof(AttributeMetadata.MetadataId), attributeId);
        TestMetadata.Set(attribute, "IsManaged", true);
        var entityMetadata = TestMetadata.Entity("account", "Account", attribute);
        TestMetadata.Set(entityMetadata, nameof(EntityMetadata.MetadataId), entityId);
        TestMetadata.Set(entityMetadata, "IsManaged", false);

        var oneToMany = new OneToManyRelationshipMetadata { SchemaName = "account_contact_secret" };
        TestMetadata.Set(oneToMany, "MetadataId", oneToManyId);
        TestMetadata.Set(oneToMany, "IsManaged", false);
        var manyToMany = new ManyToManyRelationshipMetadata { SchemaName = "account_contact_keys" };
        TestMetadata.Set(manyToMany, "MetadataId", manyToManyId);
        TestMetadata.Set(manyToMany, "IsManaged", true);
        TestMetadata.Set(entityMetadata, nameof(EntityMetadata.OneToManyRelationships), new[] { oneToMany });
        TestMetadata.Set(entityMetadata, nameof(EntityMetadata.ManyToManyRelationships), new[] { manyToMany });

        var optionSet = new OptionSetMetadata { Name = "new_secretlevels", DisplayName = TestMetadata.Lbl("Secret levels") };
        TestMetadata.Set(optionSet, "MetadataId", optionSetId);
        TestMetadata.Set(optionSet, "IsManaged", false);

        using var fake = new FakeSdkClient
        {
            OnExecute = request => request switch
            {
                RetrieveMetadataChangesRequest => new RetrieveMetadataChangesResponse
                {
                    Results = { ["EntityMetadata"] = new EntityMetadataCollection { entityMetadata } }
                },
                RetrieveOptionSetRequest => new RetrieveOptionSetResponse
                {
                    Results = { ["OptionSetMetadata"] = optionSet }
                },
                _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'.")
            },
            OnRetrieveMultiple = query => query is QueryExpression qe
                ? qe.EntityName switch
                {
                    "role" => new EntityCollection(new[] { new Entity("role", roleId) { ["name"] = "System Customizer", ["ismanaged"] = true } }),
                    "environmentvariabledefinition" => new EntityCollection(new[]
                    {
                        new Entity("environmentvariabledefinition", environmentDefinitionId)
                        {
                            ["displayname"] = "Feature flag",
                            ["schemaname"] = "abiz_FeatureFlag",
                            ["ismanaged"] = false
                        }
                    }),
                    "environmentvariablevalue" => new EntityCollection(new[]
                    {
                        new Entity("environmentvariablevalue", environmentValueId)
                        {
                            ["ismanaged"] = true,
                            ["def.displayname"] = new AliasedValue("environmentvariabledefinition", "displayname", "Sensitive flag"),
                            ["def.schemaname"] = new AliasedValue("environmentvariabledefinition", "schemaname", "abiz_SensitiveFlag")
                        }
                    }),
                    "solution" => new EntityCollection(new[] { new Entity("solution", baseSolutionId) { ["ismanaged"] = true } }),
                    _ => new EntityCollection()
                }
                : new EntityCollection()
        };

        var rows = new[]
        {
            DependencyRow(1, entityId, 2, attributeId, baseSolutionId),
            DependencyRow(3, oneToManyId, 10, manyToManyId),
            DependencyRow(9, optionSetId, 20, roleId),
            DependencyRow(380, environmentDefinitionId, 381, environmentValueId)
        };

        var context = MissingDependencyResolver.Resolve(fake.Client, rows);

        Assert.AreEqual("Account", context.GetComponent(1, entityId)?.DisplayName);
        Assert.AreEqual("account", context.GetComponent(1, entityId)?.SchemaName);
        Assert.AreEqual("Secret", context.GetComponent(2, attributeId)?.DisplayName);
        Assert.AreEqual("account.new_secret", context.GetComponent(2, attributeId)?.SchemaName);
        Assert.IsTrue(context.GetComponent(2, attributeId)?.IsManaged);
        Assert.AreEqual("account_contact_secret", context.GetComponent(3, oneToManyId)?.SchemaName);
        Assert.AreEqual("account_contact_keys", context.GetComponent(10, manyToManyId)?.SchemaName);
        Assert.IsTrue(context.GetComponent(10, manyToManyId)?.IsManaged);
        Assert.AreEqual("Secret levels", context.GetComponent(9, optionSetId)?.DisplayName);
        Assert.AreEqual("System Customizer", context.GetComponent(20, roleId)?.SchemaName);
        Assert.AreEqual("Feature flag", context.GetComponent(380, environmentDefinitionId)?.DisplayName);
        Assert.AreEqual("abiz_FeatureFlag", context.GetComponent(380, environmentDefinitionId)?.SchemaName);
        Assert.AreEqual("Sensitive flag", context.GetComponent(381, environmentValueId)?.DisplayName);
        Assert.AreEqual("abiz_SensitiveFlag", context.GetComponent(381, environmentValueId)?.SchemaName);
        Assert.IsTrue(context.GetComponent(381, environmentValueId)?.IsManaged);
        Assert.IsTrue(context.GetBaseSolutionManaged(rows[0], "requiredcomponentbasesolutionid"));
    }

    [TestMethod]
    public void Resolve_MultipleOptionSets_UsesRetrieveAllOptionSets()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var first = new OptionSetMetadata { Name = "new_first", DisplayName = TestMetadata.Lbl("First") };
        var second = new OptionSetMetadata { Name = "new_second", DisplayName = TestMetadata.Lbl("Second") };
        TestMetadata.Set(first, "MetadataId", firstId);
        TestMetadata.Set(second, "MetadataId", secondId);
        using var fake = new FakeSdkClient
        {
            OnExecute = request => request switch
            {
                RetrieveAllOptionSetsRequest => new RetrieveAllOptionSetsResponse
                {
                    Results = { ["OptionSetMetadata"] = new OptionSetMetadataBase[] { first, second } }
                },
                _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'.")
            },
            OnRetrieveMultiple = _ => new EntityCollection()
        };

        var context = MissingDependencyResolver.Resolve(fake.Client, new[]
        {
            DependencyRow(9, firstId, 9, secondId)
        });

        Assert.AreEqual("First", context.GetComponent(9, firstId)?.DisplayName);
        Assert.AreEqual("new_first", context.GetComponent(9, firstId)?.SchemaName);
        Assert.AreEqual("Second", context.GetComponent(9, secondId)?.DisplayName);
        Assert.AreEqual("new_second", context.GetComponent(9, secondId)?.SchemaName);
    }

    [TestMethod]
    public void Resolve_MetadataAndQueryFailuresAreBestEffort()
    {
        using var fake = new FakeSdkClient
        {
            OnExecute = _ => throw new InvalidOperationException("metadata unavailable"),
            OnRetrieveMultiple = _ => throw new InvalidOperationException("query unavailable")
        };
        var entityId = Guid.NewGuid();
        var attributeId = Guid.NewGuid();
        var relationshipId = Guid.NewGuid();
        var optionSetId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var environmentValueId = Guid.NewGuid();
        var solutionId = Guid.NewGuid();

        var context = MissingDependencyResolver.Resolve(fake.Client, new[]
        {
            DependencyRow(1, entityId, 20, roleId, solutionId),
            DependencyRow(2, attributeId, 3, relationshipId),
            DependencyRow(9, optionSetId, 381, environmentValueId)
        });

        Assert.AreEqual(0, context.Components.Count);
        Assert.AreEqual(0, context.BaseSolutionManaged.Count);
    }

    private static Entity DependencyRow(
        int requiredType,
        Guid requiredId,
        int dependentType,
        Guid dependentId,
        Guid? baseSolutionId = null) =>
        new("missingdependency")
        {
            ["requiredcomponenttype"] = new OptionSetValue(requiredType),
            ["requiredcomponentobjectid"] = requiredId,
            ["dependentcomponenttype"] = new OptionSetValue(dependentType),
            ["dependentcomponentobjectid"] = dependentId,
            ["requiredcomponentbasesolutionid"] = baseSolutionId
        };
}
