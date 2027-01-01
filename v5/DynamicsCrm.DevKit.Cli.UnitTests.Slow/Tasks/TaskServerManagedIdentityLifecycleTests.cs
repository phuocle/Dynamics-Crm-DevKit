#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Shared.Models;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Tasks;

/// <summary>
/// Unit tests for DEVKIT-IDENTITY-001 (L575.2) standalone managedidentity lifecycle.
/// Class name intentionally contains TaskServerManagedIdentityAndGetTypesTests to match the task test filter.
/// </summary>
[TestClass]
public sealed class TaskServerManagedIdentityAndGetTypesTests_Lifecycle
{
    private sealed class InMemoryIdentityOrg
    {
        public List<Entity> Identities { get; } = new();
        public List<Entity> Assemblies { get; } = new();
        public List<Entity> Packages { get; } = new();
        public bool LookupIsValidForUpdate { get; set; } = true;
        public List<OrganizationRequest> WriteRequests { get; } = new();

        public IOrganizationService CreateFakeService()
        {
            var service = A.Fake<IOrganizationService>();

            A.CallTo(() => service.RetrieveMultiple(A<QueryBase>.Ignored))
                .ReturnsLazily((QueryBase query) => HandleRetrieveMultiple(query));

            A.CallTo(() => service.Retrieve(A<string>.Ignored, A<Guid>.Ignored, A<ColumnSet>.Ignored))
                .ReturnsLazily((string entityName, Guid id, ColumnSet _) => HandleRetrieve(entityName, id));

            A.CallTo(() => service.Execute(A<OrganizationRequest>.Ignored))
                .ReturnsLazily((OrganizationRequest request) => HandleExecute(request));

            return service;
        }

        private EntityCollection HandleRetrieveMultiple(QueryBase query)
        {
            if (query is not QueryExpression qe) return new EntityCollection();
            var source = qe.EntityName switch
            {
                "managedidentity" => Identities,
                "pluginassembly" => Assemblies,
                "pluginpackage" => Packages,
                _ => new List<Entity>()
            };
            return new EntityCollection(source.Where(e => MatchesCriteria(e, qe.Criteria)).ToList());
        }

        private Entity HandleRetrieve(string entityName, Guid id)
        {
            var list = entityName switch
            {
                "managedidentity" => Identities,
                "pluginassembly" => Assemblies,
                "pluginpackage" => Packages,
                _ => new List<Entity>()
            };
            return list.First(e => e.Id == id);
        }

        private OrganizationResponse HandleExecute(OrganizationRequest request)
        {
            if (request is RetrieveAttributeRequest)
            {
                var meta = new LookupAttributeMetadata { LogicalName = "managedidentityid" };
                typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.IsValidForUpdate))!
                    .SetValue(meta, LookupIsValidForUpdate);
                return new RetrieveAttributeResponse
                {
                    Results = { ["AttributeMetadata"] = meta }
                };
            }

            if (request is CreateRequest createReq)
            {
                WriteRequests.Add(createReq);
                var target = createReq.Target;
                var id = target.Id != Guid.Empty
                    ? target.Id
                    : target.GetAttributeValue<Guid?>("managedidentityid") ?? Guid.NewGuid();
                target.Id = id;
                if (target.LogicalName == "managedidentity")
                    Identities.Add(target);
                return new CreateResponse { Results = { ["id"] = id } };
            }

            if (request is UpdateRequest updateReq)
            {
                WriteRequests.Add(updateReq);
                var target = updateReq.Target;
                var list = target.LogicalName switch
                {
                    "managedidentity" => Identities,
                    "pluginassembly" => Assemblies,
                    "pluginpackage" => Packages,
                    _ => null
                };
                var id = target.Id != Guid.Empty
                    ? target.Id
                    : target.GetAttributeValue<Guid?>(target.LogicalName + "id") ?? Guid.Empty;
                var existing = list?.FirstOrDefault(e => e.Id == id);
                if (existing != null)
                {
                    foreach (var attr in target.Attributes)
                    {
                        existing[attr.Key] = attr.Value;
                    }
                }
                return new UpdateResponse();
            }

            if (request is DeleteRequest delReq)
            {
                WriteRequests.Add(delReq);
                if (delReq.Target.LogicalName == "managedidentity")
                {
                    Identities.RemoveAll(e => e.Id == delReq.Target.Id);
                }
                return new DeleteResponse();
            }

            return new OrganizationResponse();
        }

        private static bool MatchesCriteria(Entity entity, FilterExpression? filter)
        {
            if (filter == null || filter.Conditions.Count == 0) return true;
            foreach (var c in filter.Conditions)
            {
                object? val = entity.Contains(c.AttributeName) ? entity[c.AttributeName] : null;
                if (val == null && c.AttributeName == entity.LogicalName + "id")
                    val = entity.Id;
                if (val is EntityReference er)
                    val = er.Id;

                if (c.Operator == ConditionOperator.Equal)
                {
                    if (!Equals(val, c.Values.FirstOrDefault())) return false;
                }
                else if (c.Operator == ConditionOperator.NotNull)
                {
                    if (val == null) return false;
                }
                else if (c.Operator == ConditionOperator.Like)
                {
                    var pattern = (c.Values.FirstOrDefault()?.ToString() ?? string.Empty).Replace("%", string.Empty);
                    if (val?.ToString()?.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) < 0) return false;
                }
            }
            return true;
        }
    }

    [TestMethod]
    public void ManagedIdentity_ListAndDetail_SupportsMultipleBindingsNotOneToOne()
    {
        var org = new InMemoryIdentityOrg();
        var tenantId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var m1Id = Guid.NewGuid();
        var a1Id = Guid.NewGuid();
        var a2Id = Guid.NewGuid();
        var p1Id = Guid.NewGuid();

        org.Identities.Add(new Entity("managedidentity", m1Id)
        {
            ["name"] = "SharedIdentity-M1",
            ["tenantid"] = tenantId,
            ["applicationid"] = appId,
            ["ismanaged"] = false
        });
        org.Assemblies.Add(new Entity("pluginassembly", a1Id)
        {
            ["name"] = "Contoso.A1",
            ["publickeytoken"] = "a1b2c3d4e5f60708",
            ["managedidentityid"] = new EntityReference("managedidentity", m1Id),
            ["ismanaged"] = false
        });
        org.Assemblies.Add(new Entity("pluginassembly", a2Id)
        {
            ["name"] = "Contoso.A2",
            ["publickeytoken"] = "a1b2c3d4e5f60709",
            ["managedidentityid"] = new EntityReference("managedidentity", m1Id),
            ["ismanaged"] = true
        });
        org.Packages.Add(new Entity("pluginpackage", p1Id)
        {
            ["name"] = "dev_P1",
            ["managedidentityid"] = new EntityReference("managedidentity", m1Id),
            ["ismanaged"] = false
        });

        var handler = new TaskServerManagedIdentity(org.CreateFakeService());

        var listRes = handler.Execute(new ManagedIdentityRequest { Action = "list" });
        Assert.IsTrue(listRes.Succeeded);
        Assert.AreEqual(1, listRes.Identities.Count);
        Assert.AreEqual(3, listRes.Identities[0].BindingCount);

        var detailByTenantApp = handler.Execute(new ManagedIdentityRequest
        {
            Action = "detail",
            TenantId = tenantId.ToString("D"),
            ApplicationId = appId.ToString("D")
        });
        Assert.IsTrue(detailByTenantApp.Succeeded);
        Assert.AreEqual(m1Id, detailByTenantApp.IdentityId);
        Assert.AreEqual(3, detailByTenantApp.Identity!.BindingCount);
        Assert.AreEqual(0, org.WriteRequests.Count);
    }

    [TestMethod]
    public void ManagedIdentity_Create_Standalone_ValidatesTenantAndPreventsDuplicate()
    {
        var org = new InMemoryIdentityOrg();
        var expectedTenant = Guid.NewGuid();
        var wrongTenant = Guid.NewGuid();
        var appId = Guid.NewGuid();

        var handler = new TaskServerManagedIdentity(org.CreateFakeService());

        var wrongTenantRes = handler.Execute(new ManagedIdentityRequest
        {
            Action = "create",
            TenantId = wrongTenant.ToString("D"),
            ExpectedTenantId = expectedTenant.ToString("D"),
            ApplicationId = appId.ToString("D")
        });
        Assert.IsFalse(wrongTenantRes.Succeeded);
        Assert.IsTrue(wrongTenantRes.Errors.Any(e => e.Contains("Tenant mismatch", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(0, org.WriteRequests.Count);

        var createdRes = handler.Execute(new ManagedIdentityRequest
        {
            Action = "create",
            TenantId = expectedTenant.ToString("D"),
            ExpectedTenantId = expectedTenant.ToString("D"),
            ApplicationId = appId.ToString("D"),
            Name = "Contoso-MI"
        });
        Assert.IsTrue(createdRes.Succeeded);
        Assert.IsNotNull(createdRes.IdentityId);
        Assert.AreEqual(1, org.WriteRequests.OfType<CreateRequest>().Count());

        var duplicateRes = handler.Execute(new ManagedIdentityRequest
        {
            Action = "create",
            TenantId = expectedTenant.ToString("D"),
            ApplicationId = appId.ToString("D")
        });
        Assert.IsFalse(duplicateRes.Succeeded);
        Assert.AreEqual(createdRes.IdentityId, duplicateRes.ExistingIdentityId);
        Assert.AreEqual(1, org.WriteRequests.OfType<CreateRequest>().Count());
    }

    [TestMethod]
    public void ManagedIdentity_Bind_Rebind_AndRejectUnsignedAssembly()
    {
        var org = new InMemoryIdentityOrg();
        var tenantId = Guid.NewGuid();
        var m1Id = Guid.NewGuid();
        var m2Id = Guid.NewGuid();
        var signedAsmId = Guid.NewGuid();
        var unsignedAsmId = Guid.NewGuid();
        var pkgId = Guid.NewGuid();

        org.Identities.Add(new Entity("managedidentity", m1Id) { ["name"] = "M1", ["tenantid"] = tenantId, ["applicationid"] = Guid.NewGuid(), ["ismanaged"] = false });
        org.Identities.Add(new Entity("managedidentity", m2Id) { ["name"] = "M2", ["tenantid"] = tenantId, ["applicationid"] = Guid.NewGuid(), ["ismanaged"] = false });
        org.Assemblies.Add(new Entity("pluginassembly", signedAsmId) { ["name"] = "SignedAsm", ["publickeytoken"] = "1122334455667788", ["ismanaged"] = false });
        org.Assemblies.Add(new Entity("pluginassembly", unsignedAsmId) { ["name"] = "UnsignedAsm", ["publickeytoken"] = "", ["ismanaged"] = false });
        org.Packages.Add(new Entity("pluginpackage", pkgId) { ["name"] = "dev_Pkg", ["ismanaged"] = false });

        var handler = new TaskServerManagedIdentity(org.CreateFakeService());

        // Unsigned assembly rejected
        var unsignedRes = handler.Execute(new ManagedIdentityRequest
        {
            Action = "bind",
            Id = m1Id.ToString("D"),
            TargetType = "assembly",
            TargetId = unsignedAsmId.ToString("D")
        });
        Assert.IsFalse(unsignedRes.Succeeded);
        Assert.IsTrue(unsignedRes.Errors.Any(e => e.Contains("unsigned", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(0, org.WriteRequests.Count);

        // Bind M1 -> SignedAsm
        var bind1 = handler.Execute(new ManagedIdentityRequest
        {
            Action = "bind",
            Id = m1Id.ToString("D"),
            TargetType = "assembly",
            TargetId = signedAsmId.ToString("D")
        });
        Assert.IsTrue(bind1.Succeeded);
        Assert.IsNull(bind1.BindingChange!.PreviousIdentityId);
        Assert.AreEqual(m1Id, bind1.BindingChange.NewIdentityId);
        Assert.AreEqual(m1Id, bind1.BindingChange.VerifiedIdentityId);
        Assert.IsTrue(bind1.BindingChange.Verified);

        // Re-bind SignedAsm M1 -> M2
        var rebind = handler.Execute(new ManagedIdentityRequest
        {
            Action = "bind",
            Id = m2Id.ToString("D"),
            TargetType = "assembly",
            TargetId = signedAsmId.ToString("D")
        });
        Assert.IsTrue(rebind.Succeeded);
        Assert.AreEqual(m1Id, rebind.BindingChange!.PreviousIdentityId);
        Assert.AreEqual(m2Id, rebind.BindingChange.NewIdentityId);
        Assert.IsTrue(rebind.BindingChange.Verified);

        // Non-updatable lookup rejected
        org.LookupIsValidForUpdate = false;
        var blockedLookup = handler.Execute(new ManagedIdentityRequest
        {
            Action = "bind",
            Id = m1Id.ToString("D"),
            TargetType = "package",
            TargetId = pkgId.ToString("D")
        });
        Assert.IsFalse(blockedLookup.Succeeded);
        Assert.IsTrue(blockedLookup.Errors.Any(e => e.Contains("does not allow update", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void ManagedIdentity_UnbindA1_KeepsP1_BlocksDeleteM1_ThenDeletesWhenZeroBindings()
    {
        var org = new InMemoryIdentityOrg();
        var m1Id = Guid.NewGuid();
        var a1Id = Guid.NewGuid();
        var p1Id = Guid.NewGuid();

        org.Identities.Add(new Entity("managedidentity", m1Id)
        {
            ["name"] = "M1",
            ["tenantid"] = Guid.NewGuid(),
            ["applicationid"] = Guid.NewGuid(),
            ["ismanaged"] = false
        });
        org.Assemblies.Add(new Entity("pluginassembly", a1Id)
        {
            ["name"] = "A1",
            ["publickeytoken"] = "a1b2c3d4e5f60708",
            ["managedidentityid"] = new EntityReference("managedidentity", m1Id),
            ["ismanaged"] = false
        });
        org.Packages.Add(new Entity("pluginpackage", p1Id)
        {
            ["name"] = "P1",
            ["managedidentityid"] = new EntityReference("managedidentity", m1Id),
            ["ismanaged"] = false
        });

        var handler = new TaskServerManagedIdentity(org.CreateFakeService());

        // Unbind A1 -> P1 must remain bound, M1 must NOT be deleted
        var unbindA1 = handler.Execute(new ManagedIdentityRequest
        {
            Action = "unbind",
            TargetType = "assembly",
            TargetId = a1Id.ToString("D")
        });
        Assert.IsTrue(unbindA1.Succeeded);
        Assert.AreEqual(m1Id, unbindA1.BindingChange!.PreviousIdentityId);
        Assert.IsNull(unbindA1.BindingChange.NewIdentityId);
        Assert.IsTrue(unbindA1.BindingChange.Verified);
        Assert.AreEqual(1, unbindA1.RemainingBindings.Count);
        Assert.AreEqual(p1Id, unbindA1.RemainingBindings[0].TargetId);
        Assert.AreEqual(0, org.WriteRequests.OfType<DeleteRequest>().Count());
        Assert.AreEqual(m1Id, org.Packages[0].GetAttributeValue<EntityReference>("managedidentityid")?.Id);

        // Attempt to delete M1 while P1 still bound -> BLOCKED
        var blockedDelete = handler.Execute(new ManagedIdentityRequest
        {
            Action = "delete",
            Id = m1Id.ToString("D")
        });
        Assert.IsFalse(blockedDelete.Succeeded);
        Assert.IsFalse(blockedDelete.Deleted);
        Assert.AreEqual(1, blockedDelete.BlockingBindings.Count);
        Assert.AreEqual(p1Id, blockedDelete.BlockingBindings[0].TargetId);
        Assert.AreEqual(0, org.WriteRequests.OfType<DeleteRequest>().Count());

        // Unbind P1, then delete M1 -> succeeds
        var unbindP1 = handler.Execute(new ManagedIdentityRequest
        {
            Action = "unbind",
            TargetType = "package",
            TargetId = p1Id.ToString("D")
        });
        Assert.IsTrue(unbindP1.Succeeded);
        Assert.AreEqual(0, unbindP1.RemainingBindings.Count);

        var deleteM1 = handler.Execute(new ManagedIdentityRequest
        {
            Action = "delete",
            Id = m1Id.ToString("D")
        }, confirm: _ => true);
        Assert.IsTrue(deleteM1.Succeeded);
        Assert.IsTrue(deleteM1.Deleted);
        Assert.AreEqual(1, org.WriteRequests.OfType<DeleteRequest>().Count());
    }

    [TestMethod]
    public void ManagedIdentity_Update_DryRun_AndCancelledConfirmation()
    {
        var org = new InMemoryIdentityOrg();
        var m1Id = Guid.NewGuid();
        org.Identities.Add(new Entity("managedidentity", m1Id)
        {
            ["name"] = "OldName",
            ["tenantid"] = Guid.NewGuid(),
            ["applicationid"] = Guid.NewGuid(),
            ["ismanaged"] = false
        });

        var handler = new TaskServerManagedIdentity(org.CreateFakeService());

        var dryUpdate = handler.Execute(new ManagedIdentityRequest
        {
            Action = "update",
            Id = m1Id.ToString("D"),
            Name = "NewName",
            DryRun = true
        });
        Assert.IsTrue(dryUpdate.Succeeded);
        Assert.IsTrue(dryUpdate.DryRun);
        Assert.AreEqual(0, org.WriteRequests.Count);

        var realUpdate = handler.Execute(new ManagedIdentityRequest
        {
            Action = "update",
            Id = m1Id.ToString("D"),
            Name = "NewName"
        });
        Assert.IsTrue(realUpdate.Succeeded);
        Assert.AreEqual("NewName", org.Identities[0].GetAttributeValue<string>("name"));
        Assert.AreEqual(1, org.WriteRequests.OfType<UpdateRequest>().Count());

        var cancelledDelete = handler.Execute(
            new ManagedIdentityRequest { Action = "delete", Id = m1Id.ToString("D") },
            confirm: _ => false);
        Assert.IsFalse(cancelledDelete.Succeeded);
        Assert.IsTrue(cancelledDelete.Cancelled);
        Assert.AreEqual(0, org.WriteRequests.OfType<DeleteRequest>().Count());
    }

    [TestMethod]
    public void ServerCommand_StandaloneManagedIdentity_NormalizesAliasesAndSkipsJsonProfile()
    {
        Assert.AreEqual("managedidentity", ServerCommand.NormalizeServerType("managedidentity"));
        Assert.AreEqual("managedidentity", ServerCommand.NormalizeServerType("managed-identity"));
        Assert.AreEqual("managedidentity", ServerCommand.NormalizeServerType("mi"));

        var cmd = new ServerCommand();
        var isProfileRequired = typeof(ServerCommand).GetMethod("IsProfileRequired", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var isJsonRequired = typeof(ServerCommand).GetMethod("IsJsonRequired", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var miArgs = new ServerCommandArgs { ServerType = "managedidentity" };
        Assert.IsFalse((bool)isProfileRequired.Invoke(cmd, new object[] { miArgs })!);
        Assert.IsFalse((bool)isJsonRequired.Invoke(cmd, new object[] { miArgs })!);
    }
}
