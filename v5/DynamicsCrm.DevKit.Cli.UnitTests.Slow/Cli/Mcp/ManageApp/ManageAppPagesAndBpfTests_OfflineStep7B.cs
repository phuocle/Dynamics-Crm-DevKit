#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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
using System.Reflection;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageApp
{
    [TestClass]
    public sealed class ManageAppPagesAndBpfTests_OfflineStep7B
    {
        // ── L314.1: update_profile ────────────────────────────────────────

        [TestMethod]
        public async Task OfflineProfile_UpdateProfile_UpdatesNameAndDescription_PreservesItemsAndDoesNotPublish()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var updatedEntities = new List<Entity>();
            var createdEntities = new List<Entity>();
            var deletedRecords = new List<(string Entity, Guid Id)>();
            var publishCalls = 0;

            ConfigureAdmin(fake);
            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();

                if (q is QueryExpression qe && qe.EntityName == "mobileofflineprofile")
                {
                    var nameCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "name");
                    if (nameCond != null)
                        return new EntityCollection(); // no duplicate for new name

                    return new EntityCollection([new Entity("mobileofflineprofile", profileId)
                    {
                        ["name"] = "P1",
                        ["description"] = "Old description",
                        ["ismanaged"] = false
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnUpdate = e => updatedEntities.Add(e);
            fake.OnCreate = e => { createdEntities.Add(e); return Guid.NewGuid(); };
            fake.OnDelete = (en, id) => deletedRecords.Add((en, id));
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is PublishXmlRequest) { publishCalls++; return new PublishXmlResponse(); }
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "update_profile",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject
                {
                    ["new_name"] = "P1 Renamed",
                    ["description"] = "Updated offline description"
                }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(1, updatedEntities.Count);
            Assert.AreEqual("mobileofflineprofile", updatedEntities[0].LogicalName);
            Assert.AreEqual(profileId, updatedEntities[0].Id);
            Assert.AreEqual("P1 Renamed", updatedEntities[0].GetAttributeValue<string>("name"));
            Assert.AreEqual("Updated offline description", updatedEntities[0].GetAttributeValue<string>("description"));
            Assert.AreEqual(0, createdEntities.Count);
            Assert.AreEqual(0, deletedRecords.Count);
            Assert.AreEqual(0, publishCalls);
            Assert.AreEqual("updated", res.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsTrue(res.StructuredContent!.Value.GetProperty("pendingPublish").GetBoolean());
            Assert.IsFalse(res.StructuredContent!.Value.GetProperty("published").GetBoolean());
        }

        [TestMethod]
        public async Task OfflineProfile_UpdateProfile_DryRun_PerformsZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var writeCount = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "mobileofflineprofile")
                {
                    if (qe.Criteria.Conditions.Any(c => c.AttributeName == "name"))
                        return new EntityCollection();
                    return new EntityCollection([new Entity("mobileofflineprofile", profileId)
                    {
                        ["name"] = "P1",
                        ["description"] = "Old",
                        ["ismanaged"] = false
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnUpdate = _ => writeCount++;
            fake.OnCreate = _ => { writeCount++; return Guid.NewGuid(); };
            fake.OnDelete = (_, _) => writeCount++;
            fake.OnExecute = req =>
            {
                if (req is PublishXmlRequest) writeCount++;
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake, dryRun: true),
                action: "update_profile",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["new_name"] = "P1 New" }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(0, writeCount);
            Assert.AreEqual("not_executed", res.StructuredContent!.Value.GetProperty("status").GetString());
        }

        // ── L314.1: update_item_filter ────────────────────────────────────

        [TestMethod]
        public async Task OfflineProfile_UpdateItemFilter_MismatchedFetchXmlEntity_BlockedBeforeWriteOrPublish()
        {
            // Mandatory spec case: profile=P1, item=account, filter targets contact -> blocked with 0 writes!
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var writeCount = 0;

            var accountMeta = CreateEntityMetadata("account", "Account", objectTypeCode: 1);
            var contactMeta = CreateEntityMetadata("contact", "Contact", objectTypeCode: 2);

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId)
                        {
                            ["name"] = "P1",
                            ["ismanaged"] = false
                        }]),
                        "mobileofflineprofileitem" => new EntityCollection([new Entity("mobileofflineprofileitem", accountItemId)
                        {
                            ["name"] = "Account",
                            ["selectedentitytypecode"] = 1,
                            ["recorddistributioncriteria"] = new OptionSetValue(1),
                            ["ismanaged"] = false
                        }]),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is RetrieveAllEntitiesRequest) return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta, contactMeta } } };
                if (req is RetrieveEntityRequest r && r.LogicalName == "account") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } };
                if (req is PublishXmlRequest) { writeCount++; return new PublishXmlResponse(); }
                return new OrganizationResponse();
            };
            fake.OnUpdate = _ => writeCount++;
            fake.OnCreate = _ => { writeCount++; return Guid.NewGuid(); };
            fake.OnDelete = (_, _) => writeCount++;

            var mismatchedFetch = "<fetch><entity name=\"contact\"><filter><condition attribute=\"statecode\" operator=\"eq\" value=\"0\" /></filter></entity></fetch>";
            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "update_item_filter",
                entityName: "account",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject
                {
                    ["criteria"] = "custom_filter",
                    ["filter_xml"] = mismatchedFetch
                }),
                cancellationToken: CancellationToken.None);

            Assert.IsTrue(res.IsError == true, "Expected mismatched FetchXML entity to be blocked.");
            Assert.AreEqual(0, writeCount, "Must perform 0 writes when FetchXML targets wrong entity.");
            var text = ExtractText(res);
            StringAssert.Contains(text, "contact");
            StringAssert.Contains(text, "account");
        }

        [TestMethod]
        public async Task OfflineProfile_UpdateItemFilter_DtdXml_BlockedBeforeWrite()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var writeCount = 0;
            var accountMeta = CreateEntityMetadata("account", "Account", objectTypeCode: 1);

            fake.OnRetrieveMultiple = q => q is QueryExpression qe
                ? qe.EntityName switch
                {
                    "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                    "mobileofflineprofileitem" => new EntityCollection([new Entity("mobileofflineprofileitem", accountItemId)
                    {
                        ["name"] = "Account",
                        ["selectedentitytypecode"] = 1,
                        ["recorddistributioncriteria"] = new OptionSetValue(1),
                        ["ismanaged"] = false
                    }]),
                    _ => new EntityCollection()
                }
                : new EntityCollection();
            fake.OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } },
                _ => new OrganizationResponse()
            };
            fake.OnUpdate = _ => writeCount++;

            var dtdFetch = "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><fetch><entity name=\"account\"/></fetch>";
            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "update_item_filter",
                entityName: "account",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject
                {
                    ["criteria"] = "custom_filter",
                    ["filter_xml"] = dtdFetch
                }),
                cancellationToken: CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            Assert.AreEqual(0, writeCount);
        }

        [TestMethod]
        public async Task OfflineProfile_UpdateItemFilter_MatchingAccountFetchXml_UpdatesWithoutImplicitPublish()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var updatedEntities = new List<Entity>();
            var publishCalls = 0;
            var accountMeta = CreateEntityMetadata("account", "Account", objectTypeCode: 1);

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                        "mobileofflineprofileitem" => new EntityCollection([new Entity("mobileofflineprofileitem", accountItemId)
                        {
                            ["name"] = "Account",
                            ["selectedentitytypecode"] = 1,
                            ["recorddistributioncriteria"] = new OptionSetValue(1),
                            ["ismanaged"] = false
                        }]),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is RetrieveAllEntitiesRequest) return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta } } };
                if (req is RetrieveEntityRequest) return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } };
                if (req is PublishXmlRequest) { publishCalls++; return new PublishXmlResponse(); }
                return new OrganizationResponse();
            };
            fake.OnUpdate = e => updatedEntities.Add(e);

            var validFetch = "<fetch><entity name=\"account\"><filter><condition attribute=\"statecode\" operator=\"eq\" value=\"0\" /></filter></entity></fetch>";
            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "update_item_filter",
                entityName: "account",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject
                {
                    ["criteria"] = "custom_filter",
                    ["filter_xml"] = validFetch
                }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(1, updatedEntities.Count);
            Assert.AreEqual("mobileofflineprofileitem", updatedEntities[0].LogicalName);
            Assert.AreEqual(accountItemId, updatedEntities[0].Id);
            Assert.AreEqual(3, updatedEntities[0].GetAttributeValue<OptionSetValue>("recorddistributioncriteria")?.Value);
            Assert.AreEqual(validFetch, updatedEntities[0].GetAttributeValue<string>("profileitementityfilter"));
            Assert.AreEqual(0, publishCalls);
            Assert.AreEqual("updated", res.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsTrue(res.StructuredContent!.Value.GetProperty("pendingPublish").GetBoolean());
            Assert.IsFalse(res.StructuredContent!.Value.GetProperty("published").GetBoolean());
        }

        [TestMethod]
        public async Task OfflineProfile_UpdateItemFilter_DryRun_PerformsZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var writeCount = 0;
            var accountMeta = CreateEntityMetadata("account", "Account", objectTypeCode: 1);

            fake.OnRetrieveMultiple = q => q is QueryExpression qe
                ? qe.EntityName switch
                {
                    "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                    "mobileofflineprofileitem" => new EntityCollection([new Entity("mobileofflineprofileitem", accountItemId)
                    {
                        ["name"] = "Account",
                        ["selectedentitytypecode"] = 1,
                        ["recorddistributioncriteria"] = new OptionSetValue(1),
                        ["ismanaged"] = false
                    }]),
                    _ => new EntityCollection()
                }
                : new EntityCollection();
            fake.OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } },
                _ => new OrganizationResponse()
            };
            fake.OnUpdate = _ => writeCount++;

            var validFetch = "<fetch><entity name=\"account\"><filter><condition attribute=\"statecode\" operator=\"eq\" value=\"0\" /></filter></entity></fetch>";
            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake, dryRun: true),
                action: "update_item_filter",
                entityName: "account",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject
                {
                    ["criteria"] = "custom_filter",
                    ["filter_xml"] = validFetch
                }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(0, writeCount);
            Assert.AreEqual("not_executed", res.StructuredContent!.Value.GetProperty("status").GetString());
        }

        // ── L314.2: assign & unassign ─────────────────────────────────────

        [TestMethod]
        public async Task OfflineProfile_AssignUser_UsesAssociateRequest_NeverPatchesSystemUser()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            AssociateRequest? capturedAssociate = null;
            var updateCalls = 0;
            var publishCalls = 0;

            var profileMeta = CreateOfflineProfileRelationshipMetadata(
                userRelSchema: "MobileOfflineProfile_SystemUser",
                teamRelSchema: "MobileOfflineProfile_Team");

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1" }]),
                        "systemuser" => new EntityCollection([new Entity("systemuser", userId) { ["fullname"] = "Alice Offline" }]),
                        "usermobileofflineprofilemembership" => new EntityCollection(),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnUpdate = _ => updateCalls++;
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is RetrieveEntityRequest r && r.LogicalName == "mobileofflineprofile")
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = profileMeta } };
                if (req is AssociateRequest assoc)
                {
                    capturedAssociate = assoc;
                    return new AssociateResponse();
                }
                if (req is UpdateRequest) updateCalls++;
                if (req is PublishXmlRequest) publishCalls++;
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "assign",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.IsNotNull(capturedAssociate, "Expected AssociateRequest to be executed.");
            Assert.AreEqual("mobileofflineprofile", capturedAssociate!.Target.LogicalName);
            Assert.AreEqual(profileId, capturedAssociate.Target.Id);
            Assert.AreEqual("MobileOfflineProfile_SystemUser", capturedAssociate.Relationship.SchemaName);
            Assert.AreEqual(1, capturedAssociate.RelatedEntities.Count);
            Assert.AreEqual("systemuser", capturedAssociate.RelatedEntities[0].LogicalName);
            Assert.AreEqual(userId, capturedAssociate.RelatedEntities[0].Id);
            Assert.AreEqual(0, updateCalls, "Must NEVER PATCH mobileofflineprofileid directly on systemuser.");
            Assert.AreEqual(0, publishCalls);
            Assert.AreEqual("assigned", res.StructuredContent!.Value.GetProperty("status").GetString());
        }

        [TestMethod]
        public async Task OfflineProfile_AssignTeam_UsesAssociateRequest_NeverPatchesTeam()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var teamId = Guid.NewGuid();
            AssociateRequest? capturedAssociate = null;
            var updateCalls = 0;

            var profileMeta = CreateOfflineProfileRelationshipMetadata(
                userRelSchema: "MobileOfflineProfile_SystemUser",
                teamRelSchema: "MobileOfflineProfile_Team");

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1" }]),
                        "team" => new EntityCollection([new Entity("team", teamId) { ["name"] = "Field Techs" }]),
                        "teammobileofflineprofilemembership" => new EntityCollection(),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnUpdate = _ => updateCalls++;
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is RetrieveEntityRequest r && r.LogicalName == "mobileofflineprofile")
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = profileMeta } };
                if (req is AssociateRequest assoc)
                {
                    capturedAssociate = assoc;
                    return new AssociateResponse();
                }
                if (req is UpdateRequest) updateCalls++;
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "assign",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["team_id"] = teamId.ToString("D") }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.IsNotNull(capturedAssociate);
            Assert.AreEqual("MobileOfflineProfile_Team", capturedAssociate!.Relationship.SchemaName);
            Assert.AreEqual("team", capturedAssociate.RelatedEntities[0].LogicalName);
            Assert.AreEqual(teamId, capturedAssociate.RelatedEntities[0].Id);
            Assert.AreEqual(0, updateCalls, "Must NEVER PATCH mobileofflineprofileid directly on team.");
            Assert.AreEqual("assigned", res.StructuredContent!.Value.GetProperty("status").GetString());
        }

        [TestMethod]
        public async Task OfflineProfile_Assign_AlreadyAssignedToSameProfile_IdempotentNoChangesZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var writeCount = 0;

            fake.OnRetrieveMultiple = q => q is QueryExpression qe
                ? qe.EntityName switch
                {
                    "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1" }]),
                    "systemuser" => new EntityCollection([new Entity("systemuser", userId) { ["fullname"] = "Alice Offline" }]),
                    "usermobileofflineprofilemembership" => new EntityCollection([new Entity("usermobileofflineprofilemembership", Guid.NewGuid())
                    {
                        ["systemuserid"] = userId,
                        ["mobileofflineprofileid"] = profileId
                    }]),
                    _ => new EntityCollection()
                }
                : new EntityCollection();
            fake.OnUpdate = _ => writeCount++;
            fake.OnExecute = req =>
            {
                if (req is AssociateRequest or DisassociateRequest or UpdateRequest) writeCount++;
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "assign",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(0, writeCount);
            Assert.AreEqual("no_changes", res.StructuredContent!.Value.GetProperty("status").GetString());
        }

        [TestMethod]
        public async Task OfflineProfile_Assign_ConflictWithAnotherProfile_BlockedZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var otherProfileId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var writeCount = 0;

            fake.OnRetrieveMultiple = q => q is QueryExpression qe
                ? qe.EntityName switch
                {
                    "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1" }]),
                    "systemuser" => new EntityCollection([new Entity("systemuser", userId)
                    {
                        ["fullname"] = "Alice Offline",
                        ["mobileofflineprofileid"] = new EntityReference("mobileofflineprofile", otherProfileId)
                    }]),
                    "usermobileofflineprofilemembership" => new EntityCollection(),
                    _ => new EntityCollection()
                }
                : new EntityCollection();
            fake.OnUpdate = _ => writeCount++;
            fake.OnExecute = req =>
            {
                if (req is AssociateRequest or DisassociateRequest or UpdateRequest) writeCount++;
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "assign",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") }),
                cancellationToken: CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            Assert.AreEqual(0, writeCount);
            StringAssert.Contains(ExtractText(res), otherProfileId.ToString("D"));
        }

        [TestMethod]
        public async Task OfflineProfile_Assign_DryRun_PerformsZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var writeCount = 0;

            fake.OnRetrieveMultiple = q => q is QueryExpression qe
                ? qe.EntityName switch
                {
                    "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1" }]),
                    "systemuser" => new EntityCollection([new Entity("systemuser", userId) { ["fullname"] = "Alice Offline" }]),
                    "usermobileofflineprofilemembership" => new EntityCollection(),
                    _ => new EntityCollection()
                }
                : new EntityCollection();
            fake.OnExecute = req =>
            {
                if (req is AssociateRequest or DisassociateRequest or UpdateRequest) writeCount++;
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake, dryRun: true),
                action: "assign",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(0, writeCount);
            Assert.AreEqual("not_executed", res.StructuredContent!.Value.GetProperty("status").GetString());
        }

        [TestMethod]
        public async Task OfflineProfile_UnassignUser_UsesDisassociateRequest_AndIdempotentWhenNotAssigned()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var isCurrentlyAssigned = true;
            DisassociateRequest? capturedDisassociate = null;
            var disassociateCalls = 0;
            var updateCalls = 0;

            var profileMeta = CreateOfflineProfileRelationshipMetadata(
                userRelSchema: "MobileOfflineProfile_SystemUser",
                teamRelSchema: "MobileOfflineProfile_Team");

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1" }]),
                        "systemuser" => new EntityCollection([new Entity("systemuser", userId) { ["fullname"] = "Alice Offline" }]),
                        "usermobileofflineprofilemembership" => isCurrentlyAssigned
                            ? new EntityCollection([new Entity("usermobileofflineprofilemembership", Guid.NewGuid())
                            {
                                ["systemuserid"] = userId,
                                ["mobileofflineprofileid"] = profileId
                            }])
                            : new EntityCollection(),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnUpdate = _ => updateCalls++;
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is RetrieveEntityRequest r && r.LogicalName == "mobileofflineprofile")
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = profileMeta } };
                if (req is DisassociateRequest dis)
                {
                    disassociateCalls++;
                    capturedDisassociate = dis;
                    isCurrentlyAssigned = false;
                    return new DisassociateResponse();
                }
                if (req is UpdateRequest) updateCalls++;
                return new OrganizationResponse();
            };

            var res1 = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "unassign",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res1.IsError == true, ExtractText(res1));
            Assert.AreEqual(1, disassociateCalls);
            Assert.IsNotNull(capturedDisassociate);
            Assert.AreEqual("MobileOfflineProfile_SystemUser", capturedDisassociate!.Relationship.SchemaName);
            Assert.AreEqual("systemuser", capturedDisassociate.RelatedEntities[0].LogicalName);
            Assert.AreEqual(0, updateCalls);
            Assert.AreEqual("unassigned", res1.StructuredContent!.Value.GetProperty("status").GetString());

            // Second call when no longer assigned -> idempotent no_changes, 0 writes
            var res2 = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "unassign",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res2.IsError == true, ExtractText(res2));
            Assert.AreEqual(1, disassociateCalls, "Second unassign must perform 0 writes.");
            Assert.AreEqual("no_changes", res2.StructuredContent!.Value.GetProperty("status").GetString());
        }

        // ── L314.3: add_association & remove_association ──────────────────

        [TestMethod]
        public async Task OfflineProfile_AddAssociation_BothItemsInProfile_CreatesAssociationWithoutImplicitPublish()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var contactItemId = Guid.NewGuid();
            var relId = Guid.NewGuid();
            var createdAssocId = Guid.NewGuid();
            CreateRequest? capturedCreate = null;
            var publishCalls = 0;

            var rel = CreateOneToManyRelationship("contact_customer_accounts", relId, referencedEntity: "account", referencingEntity: "contact");
            var accountMeta = CreateEntityMetadata("account", "Account", objectTypeCode: 1, oneToMany: [rel]);
            var contactMeta = CreateEntityMetadata("contact", "Contact", objectTypeCode: 2);

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                        "mobileofflineprofileitem" => new EntityCollection([
                            new Entity("mobileofflineprofileitem", accountItemId) { ["name"] = "Account", ["selectedentitytypecode"] = 1, ["ismanaged"] = false },
                            new Entity("mobileofflineprofileitem", contactItemId) { ["name"] = "Contact", ["selectedentitytypecode"] = 2, ["ismanaged"] = false }
                        ]),
                        "mobileofflineprofileitemassociation" => new EntityCollection(),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is RetrieveAllEntitiesRequest) return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta, contactMeta } } };
                if (req is RetrieveEntityRequest r && r.LogicalName == "account") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } };
                if (req is RetrieveEntityRequest r2 && r2.LogicalName == "contact") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = contactMeta } };
                if (req is CreateRequest cr)
                {
                    capturedCreate = cr;
                    return new CreateResponse { Results = { ["id"] = createdAssocId } };
                }
                if (req is PublishXmlRequest) { publishCalls++; return new PublishXmlResponse(); }
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "add_association",
                entityName: "account",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject
                {
                    ["relationship_name"] = "contact_customer_accounts",
                    ["target_entity"] = "contact"
                }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.IsNotNull(capturedCreate);
            Assert.AreEqual("mobileofflineprofileitemassociation", capturedCreate!.Target.LogicalName);
            Assert.AreEqual(accountItemId, capturedCreate.Target.GetAttributeValue<EntityReference>("mobileofflineprofileitemid")?.Id);
            Assert.AreEqual(relId, capturedCreate.Target.GetAttributeValue<Guid>("relationshipid"));
            Assert.AreEqual("contact_customer_accounts", capturedCreate.Target.GetAttributeValue<string>("name"));
            Assert.AreEqual("contact_customer_accounts", capturedCreate.Target.GetAttributeValue<string>("relationshipdisplayname"));
            Assert.IsFalse(capturedCreate.Target.Contains("selectedrelationshipsschema"), "Must omit selectedrelationshipsschema (no static picklist options in Dataverse metadata; passing any integer triggers 0x8004431A).");
            Assert.IsFalse(capturedCreate.Target.Contains("relationshipname"), "Must omit relationshipname (isValidForCreate=false; computed server-side by Dataverse).");
            Assert.AreEqual(0, publishCalls);
            Assert.AreEqual("created", res.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(createdAssocId.ToString("D"), res.StructuredContent!.Value.GetProperty("associationId").GetGuid().ToString("D"));
            Assert.IsTrue(res.StructuredContent!.Value.GetProperty("pendingPublish").GetBoolean());
            Assert.IsFalse(res.StructuredContent!.Value.GetProperty("published").GetBoolean());
        }

        [TestMethod]
        public async Task OfflineProfile_AddAssociation_EnablesGetRelatedEntityRecordsWhenFalse_AndOmitsInvalidCreateFields()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var docItemId = Guid.NewGuid();
            var detailItemId = Guid.NewGuid();
            var relId = Guid.NewGuid();
            var createdAssocId = Guid.NewGuid();
            var updatedItems = new List<Entity>();
            CreateRequest? capturedCreate = null;

            var rel = CreateOneToManyRelationship(
                "abiz_document_detail_document_id_abiz_document",
                relId,
                referencedEntity: "abiz_document",
                referencingEntity: "abiz_document_detail");
            var docMeta = CreateEntityMetadata("abiz_document", "Document", objectTypeCode: 10500, oneToMany: [rel]);
            var detailMeta = CreateEntityMetadata("abiz_document_detail", "Document Detail", objectTypeCode: 10501, manyToOne: [rel]);

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId)
                        {
                            ["name"] = "Union Hub - Field Offline Profile",
                            ["ismanaged"] = false
                        }]),
                        "mobileofflineprofileitem" => new EntityCollection([
                            new Entity("mobileofflineprofileitem", docItemId)
                            {
                                ["name"] = "Document",
                                ["selectedentitytypecode"] = 10500,
                                ["recorddistributioncriteria"] = new OptionSetValue(1),
                                ["getrelatedentityrecords"] = false,
                                ["ismanaged"] = false
                            },
                            new Entity("mobileofflineprofileitem", detailItemId)
                            {
                                ["name"] = "Document Detail",
                                ["selectedentitytypecode"] = 10501,
                                ["recorddistributioncriteria"] = new OptionSetValue(0),
                                ["ismanaged"] = false
                            }
                        ]),
                        "mobileofflineprofileitemassociation" => new EntityCollection(),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnUpdate = e => updatedItems.Add(e);
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is RetrieveAllEntitiesRequest) return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { docMeta, detailMeta } } };
                if (req is RetrieveEntityRequest r && r.LogicalName == "abiz_document") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = docMeta } };
                if (req is RetrieveEntityRequest r2 && r2.LogicalName == "abiz_document_detail") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = detailMeta } };
                if (req is CreateRequest cr)
                {
                    capturedCreate = cr;
                    return new CreateResponse { Results = { ["id"] = createdAssocId } };
                }
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "add_association",
                entityName: "abiz_document",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject
                {
                    ["relationship_name"] = "abiz_document_detail_document_id_abiz_document",
                    ["target_entity"] = "abiz_document_detail"
                }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(1, updatedItems.Count, "Expected source item with getrelatedentityrecords=false to be updated to true.");
            Assert.AreEqual("mobileofflineprofileitem", updatedItems[0].LogicalName);
            Assert.AreEqual(docItemId, updatedItems[0].Id);
            Assert.IsTrue(updatedItems[0].GetAttributeValue<bool>("getrelatedentityrecords"));

            Assert.IsNotNull(capturedCreate);
            Assert.AreEqual("mobileofflineprofileitemassociation", capturedCreate!.Target.LogicalName);
            Assert.AreEqual(docItemId, capturedCreate.Target.GetAttributeValue<EntityReference>("mobileofflineprofileitemid")?.Id);
            Assert.AreEqual(relId, capturedCreate.Target.GetAttributeValue<Guid>("relationshipid"));
            Assert.AreEqual("abiz_document_detail_document_id_abiz_document", capturedCreate.Target.GetAttributeValue<string>("name"));
            Assert.AreEqual("abiz_document_detail_document_id_abiz_document", capturedCreate.Target.GetAttributeValue<string>("relationshipdisplayname"));
            Assert.IsFalse(capturedCreate.Target.Contains("selectedrelationshipsschema"));
            Assert.IsFalse(capturedCreate.Target.Contains("relationshipname"));
        }

        [TestMethod]
        public async Task OfflineProfile_AddAssociation_DuplicateMatchedByRelationshipDisplayName_BlockedZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var docItemId = Guid.NewGuid();
            var detailItemId = Guid.NewGuid();
            var relId = Guid.NewGuid();
            var existingAssocId = Guid.NewGuid();
            var writeCount = 0;

            var rel = CreateOneToManyRelationship(
                "abiz_document_detail_document_id_abiz_document",
                relId,
                referencedEntity: "abiz_document",
                referencingEntity: "abiz_document_detail");
            var docMeta = CreateEntityMetadata("abiz_document", "Document", objectTypeCode: 10500, oneToMany: [rel]);
            var detailMeta = CreateEntityMetadata("abiz_document_detail", "Document Detail", objectTypeCode: 10501);

            fake.OnRetrieveMultiple = q => q is QueryExpression qe
                ? qe.EntityName switch
                {
                    "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                    "mobileofflineprofileitem" => new EntityCollection([
                        new Entity("mobileofflineprofileitem", docItemId) { ["name"] = "Document", ["selectedentitytypecode"] = 10500, ["ismanaged"] = false },
                        new Entity("mobileofflineprofileitem", detailItemId) { ["name"] = "Document Detail", ["selectedentitytypecode"] = 10501, ["ismanaged"] = false }
                    ]),
                    "mobileofflineprofileitemassociation" => new EntityCollection([
                        new Entity("mobileofflineprofileitemassociation", existingAssocId)
                        {
                            ["mobileofflineprofileitemid"] = new EntityReference("mobileofflineprofileitem", docItemId),
                            ["relationshipname"] = "Document (Document Detail)",
                            ["relationshipdisplayname"] = "abiz_document_detail_document_id_abiz_document"
                        }
                    ]),
                    _ => new EntityCollection()
                }
                : new EntityCollection();
            fake.OnExecute = req =>
            {
                if (req is RetrieveAllEntitiesRequest) return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { docMeta, detailMeta } } };
                if (req is RetrieveEntityRequest r && r.LogicalName == "abiz_document") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = docMeta } };
                if (req is RetrieveEntityRequest r2 && r2.LogicalName == "abiz_document_detail") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = detailMeta } };
                if (req is CreateRequest) { writeCount++; return new CreateResponse(); }
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "add_association",
                entityName: "abiz_document",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["relationship_name"] = "abiz_document_detail_document_id_abiz_document" }),
                cancellationToken: CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            Assert.AreEqual(0, writeCount);
            StringAssert.Contains(ExtractText(res), "already exists");
        }

        [TestMethod]
        public async Task OfflineProfile_AddAssociation_MissingTargetItemInProfile_BlockedZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var relId = Guid.NewGuid();
            var writeCount = 0;

            var rel = CreateOneToManyRelationship("contact_customer_accounts", relId, referencedEntity: "account", referencingEntity: "contact");
            var accountMeta = CreateEntityMetadata("account", "Account", objectTypeCode: 1, oneToMany: [rel]);
            var contactMeta = CreateEntityMetadata("contact", "Contact", objectTypeCode: 2);

            fake.OnRetrieveMultiple = q => q is QueryExpression qe
                ? qe.EntityName switch
                {
                    "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                    // Only account is in profile — contact item is MISSING!
                    "mobileofflineprofileitem" => new EntityCollection([
                        new Entity("mobileofflineprofileitem", accountItemId) { ["name"] = "Account", ["selectedentitytypecode"] = 1, ["ismanaged"] = false }
                    ]),
                    _ => new EntityCollection()
                }
                : new EntityCollection();
            fake.OnExecute = req =>
            {
                if (req is RetrieveAllEntitiesRequest) return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta, contactMeta } } };
                if (req is RetrieveEntityRequest r && r.LogicalName == "account") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } };
                if (req is RetrieveEntityRequest r2 && r2.LogicalName == "contact") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = contactMeta } };
                if (req is CreateRequest) { writeCount++; return new CreateResponse(); }
                return new OrganizationResponse();
            };
            fake.OnCreate = _ => { writeCount++; return Guid.NewGuid(); };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "add_association",
                entityName: "account",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject
                {
                    ["relationship_name"] = "contact_customer_accounts",
                    ["target_entity"] = "contact"
                }),
                cancellationToken: CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            Assert.AreEqual(0, writeCount);
            StringAssert.Contains(ExtractText(res), "contact");
        }

        [TestMethod]
        public async Task OfflineProfile_AddAssociation_DuplicateAssociation_BlockedZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var contactItemId = Guid.NewGuid();
            var relId = Guid.NewGuid();
            var existingAssocId = Guid.NewGuid();
            var writeCount = 0;

            var rel = CreateOneToManyRelationship("contact_customer_accounts", relId, referencedEntity: "account", referencingEntity: "contact");
            var accountMeta = CreateEntityMetadata("account", "Account", objectTypeCode: 1, oneToMany: [rel]);
            var contactMeta = CreateEntityMetadata("contact", "Contact", objectTypeCode: 2);

            fake.OnRetrieveMultiple = q => q is QueryExpression qe
                ? qe.EntityName switch
                {
                    "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                    "mobileofflineprofileitem" => new EntityCollection([
                        new Entity("mobileofflineprofileitem", accountItemId) { ["name"] = "Account", ["selectedentitytypecode"] = 1, ["ismanaged"] = false },
                        new Entity("mobileofflineprofileitem", contactItemId) { ["name"] = "Contact", ["selectedentitytypecode"] = 2, ["ismanaged"] = false }
                    ]),
                    "mobileofflineprofileitemassociation" => new EntityCollection([
                        new Entity("mobileofflineprofileitemassociation", existingAssocId)
                        {
                            ["mobileofflineprofileitemid"] = new EntityReference("mobileofflineprofileitem", accountItemId),
                            ["relationshipid"] = relId,
                            ["relationshipname"] = "contact_customer_accounts"
                        }
                    ]),
                    _ => new EntityCollection()
                }
                : new EntityCollection();
            fake.OnExecute = req =>
            {
                if (req is RetrieveAllEntitiesRequest) return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta, contactMeta } } };
                if (req is RetrieveEntityRequest r && r.LogicalName == "account") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } };
                if (req is RetrieveEntityRequest r2 && r2.LogicalName == "contact") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = contactMeta } };
                if (req is CreateRequest) { writeCount++; return new CreateResponse(); }
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "add_association",
                entityName: "account",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["relationship_name"] = "contact_customer_accounts" }),
                cancellationToken: CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            Assert.AreEqual(0, writeCount);
            StringAssert.Contains(ExtractText(res), "already exists");
        }

        [TestMethod]
        public async Task OfflineProfile_AddAssociation_DryRun_PerformsZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var contactItemId = Guid.NewGuid();
            var relId = Guid.NewGuid();
            var writeCount = 0;

            var rel = CreateOneToManyRelationship("contact_customer_accounts", relId, referencedEntity: "account", referencingEntity: "contact");
            var accountMeta = CreateEntityMetadata("account", "Account", objectTypeCode: 1, oneToMany: [rel]);
            var contactMeta = CreateEntityMetadata("contact", "Contact", objectTypeCode: 2);

            fake.OnRetrieveMultiple = q => q is QueryExpression qe
                ? qe.EntityName switch
                {
                    "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                    "mobileofflineprofileitem" => new EntityCollection([
                        new Entity("mobileofflineprofileitem", accountItemId) { ["name"] = "Account", ["selectedentitytypecode"] = 1, ["ismanaged"] = false },
                        new Entity("mobileofflineprofileitem", contactItemId) { ["name"] = "Contact", ["selectedentitytypecode"] = 2, ["ismanaged"] = false }
                    ]),
                    "mobileofflineprofileitemassociation" => new EntityCollection(),
                    _ => new EntityCollection()
                }
                : new EntityCollection();
            fake.OnExecute = req =>
            {
                if (req is RetrieveAllEntitiesRequest) return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta, contactMeta } } };
                if (req is RetrieveEntityRequest r && r.LogicalName == "account") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } };
                if (req is RetrieveEntityRequest r2 && r2.LogicalName == "contact") return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = contactMeta } };
                if (req is CreateRequest) { writeCount++; return new CreateResponse(); }
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake, dryRun: true),
                action: "add_association",
                entityName: "account",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["relationship_name"] = "contact_customer_accounts" }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(0, writeCount);
            Assert.AreEqual("not_executed", res.StructuredContent!.Value.GetProperty("status").GetString());
        }

        [TestMethod]
        public async Task OfflineProfile_RemoveAssociation_DeletesOnlyAssociation_PreservesItemsAndNoPublish()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var contactItemId = Guid.NewGuid();
            var assocId = Guid.NewGuid();
            var relId = Guid.NewGuid();
            var deletedTargets = new List<EntityReference>();
            var directDeletes = new List<(string Entity, Guid Id)>();
            var updateCalls = 0;
            var publishCalls = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                        "mobileofflineprofileitem" => new EntityCollection([
                            new Entity("mobileofflineprofileitem", accountItemId) { ["name"] = "Account", ["selectedentitytypecode"] = 1, ["ismanaged"] = false },
                            new Entity("mobileofflineprofileitem", contactItemId) { ["name"] = "Contact", ["selectedentitytypecode"] = 2, ["ismanaged"] = false }
                        ]),
                        "mobileofflineprofileitemassociation" => new EntityCollection([
                            new Entity("mobileofflineprofileitemassociation", assocId)
                            {
                                ["mobileofflineprofileitemid"] = new EntityReference("mobileofflineprofileitem", accountItemId),
                                ["relationshipid"] = relId,
                                ["relationshipname"] = "contact_customer_accounts",
                                ["ismanaged"] = false
                            }
                        ]),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnDelete = (en, id) => directDeletes.Add((en, id));
            fake.OnUpdate = _ => updateCalls++;
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is DeleteRequest dr)
                {
                    deletedTargets.Add(dr.Target);
                    return new DeleteResponse();
                }
                if (req is PublishXmlRequest) publishCalls++;
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake, bypassElicitation: true),
                action: "remove_association",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["association_id"] = assocId.ToString("D") }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(1, deletedTargets.Count);
            Assert.AreEqual("mobileofflineprofileitemassociation", deletedTargets[0].LogicalName);
            Assert.AreEqual(assocId, deletedTargets[0].Id);
            Assert.AreEqual(0, directDeletes.Count, "Must not delete mobileofflineprofileitem records.");
            Assert.AreEqual(0, updateCalls);
            Assert.AreEqual(0, publishCalls);
            Assert.AreEqual("removed", res.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsTrue(res.StructuredContent!.Value.GetProperty("pendingPublish").GetBoolean());
            Assert.IsFalse(res.StructuredContent!.Value.GetProperty("published").GetBoolean());
        }

        [TestMethod]
        public async Task OfflineProfile_RemoveAssociation_DryRunAndCancelledConfirmation_ZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var accountItemId = Guid.NewGuid();
            var assocId = Guid.NewGuid();
            var writeCount = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                        "mobileofflineprofileitem" => new EntityCollection([
                            new Entity("mobileofflineprofileitem", accountItemId) { ["name"] = "Account", ["selectedentitytypecode"] = 1, ["ismanaged"] = false }
                        ]),
                        "mobileofflineprofileitemassociation" => new EntityCollection([
                            new Entity("mobileofflineprofileitemassociation", assocId)
                            {
                                ["mobileofflineprofileitemid"] = new EntityReference("mobileofflineprofileitem", accountItemId),
                                ["relationshipid"] = Guid.NewGuid(),
                                ["relationshipname"] = "contact_customer_accounts",
                                ["ismanaged"] = false
                            }
                        ]),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnDelete = (_, _) => writeCount++;
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is DeleteRequest or PublishXmlRequest) writeCount++;
                return new OrganizationResponse();
            };

            // 1. Dry-run -> 0 writes
            var dryRes = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake, dryRun: true),
                action: "remove_association",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["association_id"] = assocId.ToString("D") }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(dryRes.IsError == true, ExtractText(dryRes));
            Assert.AreEqual(0, writeCount);
            Assert.AreEqual("not_executed", dryRes.StructuredContent!.Value.GetProperty("status").GetString());

            // 2. Cancelled confirmation -> 0 writes
            var cancelledRes = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake, dryRun: false, bypassElicitation: false),
                action: "remove_association",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["association_id"] = assocId.ToString("D") }),
                cancellationToken: CancellationToken.None,
                askUser: (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }));

            Assert.AreEqual(0, writeCount);
            Assert.AreEqual("confirmation_declined", cancelledRes.StructuredContent!.Value.GetProperty("status").GetString());
        }

        [TestMethod]
        public async Task OfflineProfile_RemoveAssociation_MatchedByRelationshipDisplayName_DeletesAssociation()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            var docItemId = Guid.NewGuid();
            var assocId = Guid.NewGuid();
            var deletedTargets = new List<EntityReference>();
            var docMeta = CreateEntityMetadata("abiz_document", "Document", objectTypeCode: 10500);

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "mobileofflineprofile" => new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false }]),
                        "mobileofflineprofileitem" => new EntityCollection([
                            new Entity("mobileofflineprofileitem", docItemId) { ["name"] = "Document", ["selectedentitytypecode"] = 10500, ["ismanaged"] = false }
                        ]),
                        "mobileofflineprofileitemassociation" => new EntityCollection([
                            new Entity("mobileofflineprofileitemassociation", assocId)
                            {
                                ["mobileofflineprofileitemid"] = new EntityReference("mobileofflineprofileitem", docItemId),
                                ["relationshipname"] = "Document (Document Detail)",
                                ["relationshipdisplayname"] = "abiz_document_detail_document_id_abiz_document",
                                ["ismanaged"] = false
                            }
                        ]),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is RetrieveAllEntitiesRequest) return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { docMeta } } };
                if (req is RetrieveEntityRequest) return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = docMeta } };
                if (req is DeleteRequest dr)
                {
                    deletedTargets.Add(dr.Target);
                    return new DeleteResponse();
                }
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake, bypassElicitation: true),
                action: "remove_association",
                entityName: "abiz_document",
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(new JsonObject { ["relationship_name"] = "abiz_document_detail_document_id_abiz_document" }),
                cancellationToken: CancellationToken.None);

            Assert.IsFalse(res.IsError == true, ExtractText(res));
            Assert.AreEqual(1, deletedTargets.Count);
            Assert.AreEqual(assocId, deletedTargets[0].Id);
            Assert.AreEqual("abiz_document_detail_document_id_abiz_document", res.StructuredContent!.Value.GetProperty("relationshipName").GetString());
        }

        [TestMethod]
        public async Task OfflineProfile_Publish_Error0x80071140_SurfacesHintPointingToAddAssociation()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            const string faultMessage = "The profile 'Union Hub - Field Offline Profile' could not be published because it is configured to download related records only for table: 'abiz_document_detail', but no relationships are specified.";

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe && qe.EntityName == "mobileofflineprofile")
                {
                    return new EntityCollection([new Entity("mobileofflineprofile", profileId)
                    {
                        ["name"] = "Union Hub - Field Offline Profile",
                        ["ismanaged"] = false
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is PublishXmlRequest)
                {
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault
                        {
                            ErrorCode = unchecked((int)0x80071140),
                            Message = faultMessage
                        },
                        new FaultReason(faultMessage));
                }
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "publish",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(null),
                cancellationToken: CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            var text = ExtractText(res);
            StringAssert.Contains(text, "[Hint]");
            StringAssert.Contains(text, "add_association");
            StringAssert.Contains(text, profileId.ToString("D"));
            StringAssert.Contains(text, "update_item_filter");
            var structured = res.StructuredContent!.Value;
            StringAssert.Contains(structured.GetProperty("hint").GetString()!, "add_association");
            Assert.AreEqual("0x80071140", structured.GetProperty("details").GetProperty("errorCode").GetString());
        }

        [TestMethod]
        public async Task OfflineProfile_Publish_InnerFault0x80071140_SurfacesHintPointingToAddAssociation()
        {
            using var fake = new FakeSdkClient();
            var profileId = Guid.NewGuid();
            const string innerMsg = "DownloadRelatedDataOnlyMustHaveRelationship";

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                    return AdminRoleCollection();
                if (q is QueryExpression qe && qe.EntityName == "mobileofflineprofile")
                {
                    return new EntityCollection([new Entity("mobileofflineprofile", profileId)
                    {
                        ["name"] = "P1",
                        ["ismanaged"] = false
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest) return AdminWhoAmI();
                if (req is PublishXmlRequest)
                {
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault
                        {
                            ErrorCode = unchecked((int)0x80040216),
                            Message = "An unexpected error occurred.",
                            InnerFault = new OrganizationServiceFault
                            {
                                ErrorCode = unchecked((int)0x80071140),
                                Message = innerMsg
                            }
                        },
                        new FaultReason("An unexpected error occurred."));
                }
                return new OrganizationResponse();
            };

            var res = await MobileOfflineProfileOperations.RunAsync(
                CreateBundle(fake),
                action: "publish",
                entityName: null,
                id: profileId.ToString("D"),
                name: null,
                payload: McpPayload.From(null),
                cancellationToken: CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            var text = ExtractText(res);
            StringAssert.Contains(text, "[Hint]");
            StringAssert.Contains(text, "add_association");
        }

        [TestMethod]
        public void ThrowExceptionFriendly_Error0x80071140_SurfacesHintPointingToAddAssociation()
        {
            var fault = new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault
                {
                    ErrorCode = unchecked((int)0x80071140),
                    Message = "The profile could not be published because table 'abiz_document_detail' uses download related records only without relationships."
                },
                new FaultReason("The profile could not be published."));

            var res = McpToolResults.ThrowExceptionFriendly(fault);

            Assert.IsTrue(res.IsError == true);
            var text = ExtractText(res);
            StringAssert.Contains(text, "[Hint]");
            StringAssert.Contains(text, "add_association");
            StringAssert.Contains(res.StructuredContent!.Value.GetProperty("hint").GetString()!, "add_association");
        }

        // ── Helpers ───────────────────────────────────────────────────────

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false, bool bypassElicitation = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null, null, bypassElicitation);

        private static void ConfigureAdmin(FakeSdkClient fake)
        {
            fake.OnExecute = req => req is WhoAmIRequest ? AdminWhoAmI() : new OrganizationResponse();
        }

        private static WhoAmIResponse AdminWhoAmI() =>
            new() { Results = { ["UserId"] = Guid.NewGuid() } };

        private static EntityCollection AdminRoleCollection() =>
            new([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);

        private static string ExtractText(CallToolResult result) =>
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

        private static EntityMetadata CreateEntityMetadata(
            string logicalName,
            string displayName,
            int objectTypeCode,
            OneToManyRelationshipMetadata[]? oneToMany = null,
            OneToManyRelationshipMetadata[]? manyToOne = null,
            ManyToManyRelationshipMetadata[]? manyToMany = null)
        {
            var meta = TestMetadata.Entity(logicalName, displayName);
            SetMetadataProperty(meta, nameof(EntityMetadata.ObjectTypeCode), objectTypeCode);
            if (oneToMany != null)
                SetMetadataProperty(meta, nameof(EntityMetadata.OneToManyRelationships), oneToMany);
            if (manyToOne != null)
                SetMetadataProperty(meta, nameof(EntityMetadata.ManyToOneRelationships), manyToOne);
            if (manyToMany != null)
                SetMetadataProperty(meta, nameof(EntityMetadata.ManyToManyRelationships), manyToMany);
            return meta;
        }

        private static OneToManyRelationshipMetadata CreateOneToManyRelationship(
            string schemaName,
            Guid metadataId,
            string referencedEntity,
            string referencingEntity)
        {
            var rel = new OneToManyRelationshipMetadata
            {
                SchemaName = schemaName,
                MetadataId = metadataId,
                ReferencedEntity = referencedEntity,
                ReferencingEntity = referencingEntity
            };
            return rel;
        }

        private static EntityMetadata CreateOfflineProfileRelationshipMetadata(string userRelSchema, string teamRelSchema)
        {
            var userRel = new ManyToManyRelationshipMetadata
            {
                SchemaName = userRelSchema,
                MetadataId = Guid.NewGuid(),
                Entity1LogicalName = "mobileofflineprofile",
                Entity2LogicalName = "systemuser",
                IntersectEntityName = "usermobileofflineprofilemembership"
            };
            var teamRel = new ManyToManyRelationshipMetadata
            {
                SchemaName = teamRelSchema,
                MetadataId = Guid.NewGuid(),
                Entity1LogicalName = "mobileofflineprofile",
                Entity2LogicalName = "team",
                IntersectEntityName = "teammobileofflineprofilemembership"
            };
            return CreateEntityMetadata(
                "mobileofflineprofile",
                "Mobile Offline Profile",
                objectTypeCode: 9866,
                manyToMany: [userRel, teamRel]);
        }

        private static void SetMetadataProperty(object target, string propertyName, object? value)
        {
            var prop = target.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop != null && prop.CanWrite)
            {
                prop.SetValue(target, value);
                return;
            }

            var backingField = target.GetType().GetField($"_{char.ToLowerInvariant(propertyName[0])}{propertyName[1..]}", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? target.GetType().GetField($"<{propertyName}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
            backingField?.SetValue(target, value);
        }

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://offline-step7b.example.invalid");
            public string ConnectedOrgFriendlyName => "Offline Step7B Test";
            public string ConnectedOrgUniqueName => "offlinestep7b";
            public Version ConnectedOrgVersion => new(9, 2);
            public Guid TenantId => Guid.Empty;
            public string EnvironmentId => "test";
        }
    }
}
