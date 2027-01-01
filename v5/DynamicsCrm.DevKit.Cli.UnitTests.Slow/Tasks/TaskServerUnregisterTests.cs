#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Shared.Models;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Tasks;

/// <summary>
/// Unit tests for DEVKIT-UNREGISTER-001 (L399.2 / L573.2) scoped unregister by ID.
/// Class name intentionally contains TaskServerHelperCoverageTests to match the task test filter.
/// </summary>
[TestClass]
public sealed class TaskServerHelperCoverageTests_Unregister
{
    private sealed class InMemoryUnregisterOrg
    {
        public List<Entity> Packages { get; } = new();
        public List<Entity> Assemblies { get; } = new();
        public List<Entity> PluginTypes { get; } = new();
        public List<Entity> Steps { get; } = new();
        public List<Entity> Images { get; } = new();
        public List<Entity> SolutionComponents { get; } = new();
        public Dictionary<Guid, List<Entity>> DependenciesForDelete { get; } = new();
        public List<(string LogicalName, Guid Id)> DeletedTargets { get; } = new();

        public IOrganizationService CreateFakeService()
        {
            var service = A.Fake<IOrganizationService>();

            A.CallTo(() => service.RetrieveMultiple(A<QueryBase>.Ignored))
                .ReturnsLazily((QueryBase query) => HandleRetrieveMultiple(query));

            A.CallTo(() => service.Execute(A<OrganizationRequest>.Ignored))
                .ReturnsLazily((OrganizationRequest request) => HandleExecute(request));

            return service;
        }

        private EntityCollection HandleRetrieveMultiple(QueryBase query)
        {
            if (query is not QueryExpression qe) return new EntityCollection();

            return qe.EntityName switch
            {
                "pluginpackage" => FilterEntities(Packages, qe),
                "pluginassembly" => FilterEntities(Assemblies, qe),
                "plugintype" => FilterEntities(PluginTypes, qe),
                "sdkmessageprocessingstep" => FilterEntities(Steps, qe),
                "sdkmessageprocessingstepimage" => FilterEntities(Images, qe),
                "solutioncomponent" => FilterEntities(SolutionComponents, qe),
                "solutioncomponentdefinition" => new EntityCollection(new[]
                {
                    new Entity("solutioncomponentdefinition", Guid.NewGuid())
                    {
                        ["primaryentityname"] = "pluginpackage",
                        ["solutioncomponenttype"] = 10070
                    }
                }),
                _ => new EntityCollection()
            };
        }

        private OrganizationResponse HandleExecute(OrganizationRequest request)
        {
            if (request is RetrieveDependenciesForDeleteRequest depReq)
            {
                var deps = DependenciesForDelete.TryGetValue(depReq.ObjectId, out var list)
                    ? new EntityCollection(list)
                    : new EntityCollection();
                return new RetrieveDependenciesForDeleteResponse
                {
                    Results = { ["EntityCollection"] = deps }
                };
            }

            if (request is DeleteRequest delReq)
            {
                DeletedTargets.Add((delReq.Target.LogicalName, delReq.Target.Id));
                return new DeleteResponse();
            }

            return new OrganizationResponse();
        }

        private static EntityCollection FilterEntities(List<Entity> source, QueryExpression qe)
        {
            var matched = source.Where(e => MatchesCriteria(e, qe.Criteria)).ToList();
            return new EntityCollection(matched);
        }

        private static bool MatchesCriteria(Entity entity, FilterExpression? filter)
        {
            if (filter == null || filter.Conditions.Count == 0) return true;
            foreach (var condition in filter.Conditions)
            {
                var attrName = condition.AttributeName;
                object? rawValue = entity.Contains(attrName) ? entity[attrName] : null;
                if (rawValue == null && attrName == entity.LogicalName + "id")
                    rawValue = entity.Id;
                if (rawValue is EntityReference er)
                    rawValue = er.Id;

                if (condition.Operator == ConditionOperator.Equal)
                {
                    var expected = condition.Values.FirstOrDefault();
                    if (!Equals(rawValue, expected)) return false;
                }
                else if (condition.Operator == ConditionOperator.In)
                {
                    if (!condition.Values.Any(v => Equals(rawValue, v))) return false;
                }
            }
            return true;
        }
    }

    [TestMethod]
    public void Unregister_SingleAssembly_DeletesInStrictReverseOrder()
    {
        var org = new InMemoryUnregisterOrg();
        var asmId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var imageId = Guid.NewGuid();
        var secureConfigId = Guid.NewGuid();
        var solutionId = Guid.NewGuid();

        org.Assemblies.Add(new Entity("pluginassembly", asmId) { ["name"] = "Contoso.Plugins", ["ismanaged"] = false });
        org.PluginTypes.Add(new Entity("plugintype", typeId)
        {
            ["typename"] = "Contoso.Plugins.AccountCreate",
            ["pluginassemblyid"] = new EntityReference("pluginassembly", asmId),
            ["ismanaged"] = false
        });
        org.Steps.Add(new Entity("sdkmessageprocessingstep", stepId)
        {
            ["name"] = "AccountCreate: Create",
            ["plugintypeid"] = new EntityReference("plugintype", typeId),
            ["sdkmessageprocessingstepsecureconfigid"] = new EntityReference("sdkmessageprocessingstepsecureconfig", secureConfigId),
            ["ismanaged"] = false
        });
        org.Images.Add(new Entity("sdkmessageprocessingstepimage", imageId)
        {
            ["name"] = "PreImage",
            ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", stepId),
            ["ismanaged"] = false
        });
        org.SolutionComponents.Add(new Entity("solutioncomponent", Guid.NewGuid())
        {
            ["objectid"] = asmId,
            ["solutionid"] = new EntityReference("solution", solutionId),
            ["sol.uniquename"] = new AliasedValue("solution", "uniquename", "ContosoCore"),
            ["sol.friendlyname"] = new AliasedValue("solution", "friendlyname", "Contoso Core"),
            ["sol.ismanaged"] = new AliasedValue("solution", "ismanaged", false)
        });

        var handler = new TaskServerUnregister(org.CreateFakeService());
        var result = handler.Execute(
            new UnregisterRequest { TargetType = "assembly", Id = asmId.ToString("D") },
            confirm: _ => true);

        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(result.Plan.CanDelete);
        Assert.AreEqual(1, result.Plan.AffectedSolutions.Count);
        Assert.AreEqual("ContosoCore", result.Plan.AffectedSolutions[0].UniqueName);
        Assert.IsTrue(result.Plan.HasSecureConfig);
        Assert.IsFalse(result.Plan.HasSharedSecureConfig);

        CollectionAssert.AreEqual(
            new[]
            {
                ("sdkmessageprocessingstepimage", imageId),
                ("sdkmessageprocessingstep", stepId),
                ("sdkmessageprocessingstepsecureconfig", secureConfigId),
                ("plugintype", typeId),
                ("pluginassembly", asmId)
            },
            org.DeletedTargets);
    }

    [TestMethod]
    public void Unregister_PackageWithTwoTypes_SingleImage_DoesNotExpandToPackageStepTypeOrSibling()
    {
        var org = new InMemoryUnregisterOrg();
        var pkgId = Guid.NewGuid();
        var asmId = Guid.NewGuid();
        var type1Id = Guid.NewGuid();
        var type2Id = Guid.NewGuid();
        var step1Id = Guid.NewGuid();
        var image1Id = Guid.NewGuid();
        var siblingImage2Id = Guid.NewGuid();

        org.Packages.Add(new Entity("pluginpackage", pkgId) { ["name"] = "dev_P1", ["ismanaged"] = false });
        org.Assemblies.Add(new Entity("pluginassembly", asmId)
        {
            ["name"] = "Contoso.P1",
            ["packageid"] = new EntityReference("pluginpackage", pkgId),
            ["ismanaged"] = false
        });
        org.PluginTypes.Add(new Entity("plugintype", type1Id)
        {
            ["typename"] = "Contoso.P1.Type1",
            ["pluginassemblyid"] = new EntityReference("pluginassembly", asmId),
            ["ismanaged"] = false
        });
        org.PluginTypes.Add(new Entity("plugintype", type2Id)
        {
            ["typename"] = "Contoso.P1.Type2",
            ["pluginassemblyid"] = new EntityReference("pluginassembly", asmId),
            ["ismanaged"] = false
        });
        org.Steps.Add(new Entity("sdkmessageprocessingstep", step1Id)
        {
            ["name"] = "Type1: Update",
            ["plugintypeid"] = new EntityReference("plugintype", type1Id),
            ["ismanaged"] = false
        });
        org.Images.Add(new Entity("sdkmessageprocessingstepimage", image1Id)
        {
            ["name"] = "I1",
            ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", step1Id),
            ["ismanaged"] = false
        });
        org.Images.Add(new Entity("sdkmessageprocessingstepimage", siblingImage2Id)
        {
            ["name"] = "I2",
            ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", step1Id),
            ["ismanaged"] = false
        });

        var handler = new TaskServerUnregister(org.CreateFakeService());
        var plan = handler.BuildPlan(new UnregisterRequest { TargetType = "image", Id = image1Id.ToString("D") });

        Assert.IsTrue(plan.CanDelete);
        Assert.AreEqual(1, plan.DeleteOrder.Count);
        Assert.AreEqual(image1Id, plan.DeleteOrder[0].Id);
        Assert.AreEqual(0, plan.AffectedPackages.Count);
        Assert.AreEqual(0, plan.AffectedAssemblies.Count);
        Assert.AreEqual(0, plan.AffectedPluginTypes.Count);
        Assert.AreEqual(0, plan.AffectedSteps.Count);
        Assert.IsFalse(plan.DeleteOrder.Any(i => i.Id == siblingImage2Id || i.Id == step1Id || i.Id == type1Id || i.Id == type2Id || i.Id == pkgId));

        var result = handler.Execute(new UnregisterRequest { TargetType = "image", Id = image1Id.ToString("D") }, _ => true);
        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(1, org.DeletedTargets.Count);
        Assert.AreEqual(("sdkmessageprocessingstepimage", image1Id), org.DeletedTargets[0]);
    }

    [TestMethod]
    public void Unregister_PackageWithTwoTypes_FullPackage_DeletesInStrictReverseOrder()
    {
        var org = new InMemoryUnregisterOrg();
        var pkgId = Guid.NewGuid();
        var asmId = Guid.NewGuid();
        var type1Id = Guid.NewGuid();
        var type2Id = Guid.NewGuid();
        var step1Id = Guid.NewGuid();
        var image1Id = Guid.NewGuid();

        org.Packages.Add(new Entity("pluginpackage", pkgId) { ["name"] = "dev_P1", ["ismanaged"] = false });
        org.Assemblies.Add(new Entity("pluginassembly", asmId)
        {
            ["name"] = "Contoso.P1",
            ["packageid"] = new EntityReference("pluginpackage", pkgId),
            ["ismanaged"] = false
        });
        org.PluginTypes.Add(new Entity("plugintype", type1Id)
        {
            ["typename"] = "Contoso.P1.Type1",
            ["pluginassemblyid"] = new EntityReference("pluginassembly", asmId),
            ["ismanaged"] = false
        });
        org.PluginTypes.Add(new Entity("plugintype", type2Id)
        {
            ["typename"] = "Contoso.P1.Type2",
            ["pluginassemblyid"] = new EntityReference("pluginassembly", asmId),
            ["ismanaged"] = false
        });
        org.Steps.Add(new Entity("sdkmessageprocessingstep", step1Id)
        {
            ["name"] = "Type1: Create",
            ["plugintypeid"] = new EntityReference("plugintype", type1Id),
            ["ismanaged"] = false
        });
        org.Images.Add(new Entity("sdkmessageprocessingstepimage", image1Id)
        {
            ["name"] = "I1",
            ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", step1Id),
            ["ismanaged"] = false
        });

        var handler = new TaskServerUnregister(org.CreateFakeService());
        var result = handler.Execute(new UnregisterRequest { TargetType = "package", Id = pkgId.ToString("D") }, _ => true);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(1, result.Plan.AffectedAssemblies.Count);
        Assert.AreEqual(2, result.Plan.AffectedPluginTypes.Count);
        Assert.AreEqual(3, result.Plan.CascadeDeletedByDataverse.Count);
        Assert.IsTrue(result.Plan.CascadeDeletedByDataverse.Any(i => i.LogicalName == "pluginassembly" && i.Id == asmId));
        Assert.IsTrue(result.Plan.CascadeDeletedByDataverse.Any(i => i.LogicalName == "plugintype" && i.Id == type1Id));
        Assert.IsTrue(result.Plan.CascadeDeletedByDataverse.Any(i => i.LogicalName == "plugintype" && i.Id == type2Id));

        // Dataverse cascades child plugintypes and pluginassemblies automatically when pluginpackage is deleted;
        // Delete must NEVER be called directly on plugintype or pluginassembly for a package unregister.
        CollectionAssert.AreEqual(
            new[]
            {
                ("sdkmessageprocessingstepimage", image1Id),
                ("sdkmessageprocessingstep", step1Id),
                ("pluginpackage", pkgId)
            },
            org.DeletedTargets);
        Assert.IsFalse(org.DeletedTargets.Any(t => t.LogicalName is "plugintype" or "pluginassembly"));
    }

    [TestMethod]
    public void Unregister_AssemblyBelongingToPackage_FailsEarlyWithPackageCommandHint()
    {
        var org = new InMemoryUnregisterOrg();
        var pkgId = Guid.NewGuid();
        var asmId = Guid.NewGuid();
        var typeId = Guid.NewGuid();

        org.Packages.Add(new Entity("pluginpackage", pkgId) { ["name"] = "abiz_Abiz.UnionHub.Server3", ["ismanaged"] = false });
        org.Assemblies.Add(new Entity("pluginassembly", asmId)
        {
            ["name"] = "Abiz.UnionHub.Server3",
            ["packageid"] = new EntityReference("pluginpackage", pkgId),
            ["ismanaged"] = false
        });
        org.PluginTypes.Add(new Entity("plugintype", typeId)
        {
            ["typename"] = "Abiz.UnionHub.Server3.Plugin",
            ["pluginassemblyid"] = new EntityReference("pluginassembly", asmId),
            ["ismanaged"] = false
        });

        var handler = new TaskServerUnregister(org.CreateFakeService());
        var result = handler.Execute(new UnregisterRequest { TargetType = "assembly", Id = asmId.ToString("D") }, _ => true);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.Plan.CanDelete);
        Assert.AreEqual(0, org.DeletedTargets.Count);
        Assert.AreEqual(0, result.Plan.AffectedPluginTypes.Count, "Should fail early before scanning child types/steps.");
        Assert.IsTrue(result.Plan.Blockers.Any(b =>
            b.Contains($"devkit server --type unregister --target-type package --id {pkgId:D}", StringComparison.OrdinalIgnoreCase)),
            string.Join(" | ", result.Plan.Blockers));
    }

    [TestMethod]
    public void Unregister_StepWithSharedSecureConfig_PreservesSharedConfigAndOmitsSecretFromPreview()
    {
        var org = new InMemoryUnregisterOrg();
        var step1Id = Guid.NewGuid();
        var step2Id = Guid.NewGuid();
        var sharedConfigId = Guid.NewGuid();
        const string secretValue = "TOP_SECRET_API_KEY_999";

        org.Steps.Add(new Entity("sdkmessageprocessingstep", step1Id)
        {
            ["name"] = "Step1",
            ["sdkmessageprocessingstepsecureconfigid"] = new EntityReference("sdkmessageprocessingstepsecureconfig", sharedConfigId),
            ["secureconfig"] = secretValue,
            ["ismanaged"] = false
        });
        org.Steps.Add(new Entity("sdkmessageprocessingstep", step2Id)
        {
            ["name"] = "Step2",
            ["sdkmessageprocessingstepsecureconfigid"] = new EntityReference("sdkmessageprocessingstepsecureconfig", sharedConfigId),
            ["ismanaged"] = false
        });

        var handler = new TaskServerUnregister(org.CreateFakeService());
        var result = handler.Execute(new UnregisterRequest { TargetType = "step", Id = step1Id.ToString("D") }, _ => true);

        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(result.Plan.HasSecureConfig);
        Assert.IsTrue(result.Plan.HasSharedSecureConfig);
        Assert.IsFalse(result.Plan.SecureConfigs[0].WillDelete);
        Assert.IsFalse(org.DeletedTargets.Any(t => t.LogicalName == "sdkmessageprocessingstepsecureconfig"));
        Assert.AreEqual(1, org.DeletedTargets.Count);
        Assert.AreEqual(("sdkmessageprocessingstep", step1Id), org.DeletedTargets[0]);

        var serializedPreview = JsonSerializer.Serialize(result.Plan);
        Assert.IsFalse(serializedPreview.Contains(secretValue, StringComparison.Ordinal));
    }

    [TestMethod]
    public void Unregister_ManagedTarget_AndInvalidInputs_AreBlockedWithZeroDeletes()
    {
        var org = new InMemoryUnregisterOrg();
        var managedStepId = Guid.NewGuid();
        org.Steps.Add(new Entity("sdkmessageprocessingstep", managedStepId)
        {
            ["name"] = "ManagedStep",
            ["ismanaged"] = true
        });

        var handler = new TaskServerUnregister(org.CreateFakeService());

        var managedRes = handler.Execute(new UnregisterRequest { TargetType = "step", Id = managedStepId.ToString("D") }, _ => true);
        Assert.IsFalse(managedRes.Succeeded);
        Assert.IsTrue(managedRes.Plan.TargetIsManaged);

        var invalidIdRes = handler.Execute(new UnregisterRequest { TargetType = "step", Id = "not-a-guid" }, _ => true);
        Assert.IsFalse(invalidIdRes.Succeeded);

        var missingRes = handler.Execute(new UnregisterRequest { TargetType = "step", Id = Guid.NewGuid().ToString("D") }, _ => true);
        Assert.IsFalse(missingRes.Succeeded);

        var invalidTypeRes = handler.Execute(new UnregisterRequest { TargetType = "unknown", Id = Guid.NewGuid().ToString("D") }, _ => true);
        Assert.IsFalse(invalidTypeRes.Succeeded);

        Assert.AreEqual(0, org.DeletedTargets.Count);
    }

    [TestMethod]
    public void Unregister_ExternalDependency_AndOutOfPlanChildren_BlockDeletion()
    {
        var org = new InMemoryUnregisterOrg();
        var asmId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        var externalCustomApiId = Guid.NewGuid();

        org.Assemblies.Add(new Entity("pluginassembly", asmId) { ["name"] = "Contoso.Asm", ["ismanaged"] = false });
        org.PluginTypes.Add(new Entity("plugintype", typeId)
        {
            ["typename"] = "Contoso.Asm.ApiHandler",
            ["pluginassemblyid"] = new EntityReference("pluginassembly", asmId),
            ["ismanaged"] = false
        });
        org.DependenciesForDelete[typeId] = new List<Entity>
        {
            new Entity("dependency", Guid.NewGuid())
            {
                ["dependentcomponentobjectid"] = externalCustomApiId,
                ["dependentcomponenttype"] = new OptionSetValue(10050)
            }
        };

        var handler = new TaskServerUnregister(org.CreateFakeService());

        var extDepRes = handler.Execute(new UnregisterRequest { TargetType = "assembly", Id = asmId.ToString("D") }, _ => true);
        Assert.IsFalse(extDepRes.Succeeded);
        Assert.AreEqual(1, extDepRes.Plan.ExternalDependencies.Count);
        Assert.AreEqual(externalCustomApiId, extDepRes.Plan.ExternalDependencies[0].DependentObjectId);

        org.DependenciesForDelete.Clear();
        var noCascadeRes = handler.Execute(
            new UnregisterRequest { TargetType = "assembly", Id = asmId.ToString("D"), CascadeChildren = false },
            _ => true);
        Assert.IsFalse(noCascadeRes.Succeeded);
        Assert.IsTrue(noCascadeRes.Plan.Blockers.Any(b => b.Contains("outside the deletion plan", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(0, org.DeletedTargets.Count);
    }

    [TestMethod]
    public void Unregister_DryRunAndCancelledConfirmation_ExecuteZeroDeletes()
    {
        var org = new InMemoryUnregisterOrg();
        var imageId = Guid.NewGuid();
        org.Images.Add(new Entity("sdkmessageprocessingstepimage", imageId)
        {
            ["name"] = "PostImage",
            ["ismanaged"] = false
        });

        var handler = new TaskServerUnregister(org.CreateFakeService());

        var dryRunRes = handler.Execute(new UnregisterRequest { TargetType = "image", Id = imageId.ToString("D"), DryRun = true });
        Assert.IsTrue(dryRunRes.Succeeded);
        Assert.IsTrue(dryRunRes.DryRun);
        Assert.AreEqual(0, dryRunRes.DeletedItems.Count);
        Assert.AreEqual(0, org.DeletedTargets.Count);

        var cancelledRes = handler.Execute(
            new UnregisterRequest { TargetType = "image", Id = imageId.ToString("D") },
            confirm: _ => false);
        Assert.IsFalse(cancelledRes.Succeeded);
        Assert.IsTrue(cancelledRes.Cancelled);
        Assert.AreEqual(0, cancelledRes.DeletedItems.Count);
        Assert.AreEqual(0, org.DeletedTargets.Count);
    }

    [TestMethod]
    public void ServerCommand_StandaloneUnregister_DoesNotRequireJsonOrProfile()
    {
        var cmd = new ServerCommand();
        var isProfileRequired = typeof(ServerCommand).GetMethod("IsProfileRequired", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var isJsonRequired = typeof(ServerCommand).GetMethod("IsJsonRequired", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var unregisterArgs = new ServerCommandArgs { ServerType = "unregister" };
        var deployArgs = new ServerCommandArgs { ServerType = "servers" };

        Assert.IsFalse((bool)isProfileRequired.Invoke(cmd, new object[] { unregisterArgs })!);
        Assert.IsFalse((bool)isJsonRequired.Invoke(cmd, new object[] { unregisterArgs })!);
        Assert.IsTrue((bool)isProfileRequired.Invoke(cmd, new object[] { deployArgs })!);
        Assert.IsTrue((bool)isJsonRequired.Invoke(cmd, new object[] { deployArgs })!);
    }
}
