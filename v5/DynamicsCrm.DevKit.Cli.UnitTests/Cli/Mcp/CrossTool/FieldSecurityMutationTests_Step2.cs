#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

/// <summary>
/// DEVKIT-FIELD-001 tests: L480.1 canreadunmasked backup/undo safety,
/// L480.2 batch assign/unassign, L480.3 copy &amp; remove_permissions,
/// L480.4 effective_permissions via RetrievePrincipalAttributePrivilegesRequest.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class FieldSecurityMutationTests_Step2
{
    private string _dir = "";

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_fs_step2_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = true)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    private static JsonElement Struct(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static void SetupAdminCheck(FakeSdkClient fake, Func<QueryBase, EntityCollection> fallback)
    {
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression || (q is QueryExpression qe && qe.EntityName == "role"))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return fallback(q);
        };
    }

    [TestMethod]
    public async Task DeleteAndUndo_RoundTripsCanReadUnmasked_0_1_3_AndNull()
    {
        using var fake = new FakeSdkClient();
        var profileId = Guid.NewGuid();
        var createdEntities = new List<Entity>();
        var deletedIds = new List<(string Entity, Guid Id)>();

        fake.OnRetrieve = (entity, id, _) =>
        {
            Assert.AreEqual("fieldsecurityprofile", entity);
            return new Entity("fieldsecurityprofile", id) { ["name"] = "Masking Test", ["description"] = "desc", ["ismanaged"] = false };
        };
        SetupAdminCheck(fake, q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "fieldpermission")
            {
                return new EntityCollection(
                [
                    new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = "contact", ["attributelogicalname"] = "c0", ["canread"] = new OptionSetValue(4), ["cancreate"] = new OptionSetValue(0), ["canupdate"] = new OptionSetValue(0), ["canreadunmasked"] = new OptionSetValue(0) },
                    new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = "contact", ["attributelogicalname"] = "c1", ["canread"] = new OptionSetValue(4), ["cancreate"] = new OptionSetValue(0), ["canupdate"] = new OptionSetValue(0), ["canreadunmasked"] = new OptionSetValue(1) },
                    new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = "contact", ["attributelogicalname"] = "c3", ["canread"] = new OptionSetValue(4), ["cancreate"] = new OptionSetValue(0), ["canupdate"] = new OptionSetValue(0), ["canreadunmasked"] = new OptionSetValue(3) },
                    new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = "contact", ["attributelogicalname"] = "cnull", ["canread"] = new OptionSetValue(4), ["cancreate"] = new OptionSetValue(0), ["canupdate"] = new OptionSetValue(0) }
                ]);
            }
            return new EntityCollection();
        });
        fake.OnCreate = e => { createdEntities.Add(e); return e.Id == Guid.Empty ? Guid.NewGuid() : e.Id; };
        fake.OnDelete = (e, id) => deletedIds.Add((e, id));

        var bundle = MakeBundle(fake);
        var del = await FieldSecurityDelete.RunAsync(bundle, profileId, null, () => Task.FromResult<string?>(_dir), CancellationToken.None);
        Assert.IsFalse(del.IsError == true, Text(del));
        var backupPath = Struct(del).GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));

        var undo = await FieldSecurityDelete.UndoAsync(bundle, backupPath, () => Task.FromResult<string?>(_dir), CancellationToken.None);
        Assert.IsFalse(undo.IsError == true, Text(undo));
        Assert.AreEqual("undone", Struct(undo).GetProperty("status").GetString());

        var restoredPerms = createdEntities.Where(e => e.LogicalName == "fieldpermission").ToDictionary(e => e.GetAttributeValue<string>("attributelogicalname"));
        Assert.AreEqual(0, restoredPerms["c0"].GetAttributeValue<OptionSetValue>("canreadunmasked").Value);
        Assert.AreEqual(1, restoredPerms["c1"].GetAttributeValue<OptionSetValue>("canreadunmasked").Value);
        Assert.AreEqual(3, restoredPerms["c3"].GetAttributeValue<OptionSetValue>("canreadunmasked").Value);
        Assert.IsFalse(restoredPerms["cnull"].Attributes.ContainsKey("canreadunmasked"));
    }

    [TestMethod]
    public async Task Undo_LegacyBackupMissingCanReadUnmasked_DoesNotEscalateAndReturnsPartial()
    {
        using var fake = new FakeSdkClient();
        var createdEntities = new List<Entity>();
        SetupAdminCheck(fake, _ => new EntityCollection());
        fake.OnCreate = e => { createdEntities.Add(e); return e.Id == Guid.Empty ? Guid.NewGuid() : e.Id; };

        var legacyPath = Path.Combine(_dir, "legacy.fieldsecurity.json");
        File.WriteAllText(legacyPath, TestBackupEnvelopeHelper.Wrap(
            "field_security",
            new
            {
                profileId = Guid.NewGuid(),
                name = "Legacy Profile",
                permissions = new[]
                {
                    new { id = Guid.NewGuid(), entityName = "contact", attributeLogicalName = "devkit_ssn", canRead = 4, canCreate = 0, canUpdate = 0 }
                }
            },
            action: "delete",
            tool: "manage_admin",
            environmentHost: "test.crm.dynamics.com"));

        var undo = await FieldSecurityDelete.UndoAsync(MakeBundle(fake), legacyPath, () => Task.FromResult<string?>(_dir), CancellationToken.None);

        Assert.IsTrue(undo.IsError == true, Text(undo));
        StringAssert.StartsWith(Text(undo), "[Partial]");
        var json = Struct(undo);
        Assert.AreEqual("undone_partial", json.GetProperty("status").GetString());
        Assert.AreEqual(1, json.GetProperty("legacyMissingUnmaskedCount").GetInt32());
        var perm = createdEntities.Single(e => e.LogicalName == "fieldpermission");
        Assert.IsFalse(perm.Attributes.ContainsKey("canreadunmasked"), "Must NOT escalate unmasked rights for legacy snapshots.");
    }

    [TestMethod]
    public void BatchAssign_ReportsUpdatedNoChangesDuplicateAndPartialFailure()
    {
        using var fake = new FakeSdkClient();
        var profileId = Guid.NewGuid();
        var u1 = Guid.NewGuid();
        var u2 = Guid.NewGuid();
        var t1 = Guid.NewGuid();
        var associated = new List<Guid>();

        fake.OnRetrieve = (entity, id, _) => entity switch
        {
            "fieldsecurityprofile" => new Entity(entity, id) { ["name"] = "Sales FSP", ["ismanaged"] = false },
            "systemuser" => new Entity(entity, id) { ["fullname"] = $"User {id:N}" },
            "team" => new Entity(entity, id) { ["name"] = $"Team {id:N}" },
            _ => throw new InvalidOperationException(entity)
        };
        SetupAdminCheck(fake, q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "systemuser" && qe.Criteria.Conditions.Any(c => Equals(c.Values.FirstOrDefault(), u2)))
                return new EntityCollection([new Entity("systemuser", u2)]); // u2 already assigned
            return new EntityCollection();
        });
        var prevExec = fake.OnExecute!;
        fake.OnExecute = req =>
        {
            if (req is Microsoft.Xrm.Sdk.Messages.AssociateRequest ar)
            {
                associated.AddRange(ar.RelatedEntities.Select(r => r.Id));
                return new Microsoft.Xrm.Sdk.Messages.AssociateResponse();
            }
            return prevExec(req);
        };

        var result = FieldSecurityMembership.SetBatch(
            MakeBundle(fake), profileId,
            [u1.ToString("D"), u1.ToString("D"), u2.ToString("D"), "not-a-guid"],
            [t1.ToString("D")],
            assign: true, dryRun: false, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Partial]");
        var json = Struct(result);
        Assert.AreEqual(2, json.GetProperty("succeeded").GetInt32());
        Assert.AreEqual(1, json.GetProperty("noChanges").GetInt32());
        Assert.AreEqual(1, json.GetProperty("duplicates").GetInt32());
        Assert.AreEqual(1, json.GetProperty("failed").GetInt32());
        CollectionAssert.AreEquivalent(new[] { u1, t1 }, associated);
    }

    [TestMethod]
    public void CopyProfile_And_RemovePermissions_PreserveProfileAndDoNotCopyMembersByDefault()
    {
        using var fake = new FakeSdkClient();
        var srcId = Guid.NewGuid();
        var permId = Guid.NewGuid();
        var created = new List<Entity>();
        var deleted = new List<(string Entity, Guid Id)>();
        var associated = 0;

        fake.OnRetrieve = (entity, id, _) => new Entity(entity, id) { ["name"] = "Source FSP", ["description"] = "Source Desc", ["ismanaged"] = false };
        SetupAdminCheck(fake, q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "fieldpermission")
            {
                return new EntityCollection([new Entity("fieldpermission", permId)
                {
                    ["entityname"] = "contact",
                    ["attributelogicalname"] = "devkit_ssn",
                    ["canread"] = new OptionSetValue(4),
                    ["cancreate"] = new OptionSetValue(0),
                    ["canupdate"] = new OptionSetValue(0),
                    ["canreadunmasked"] = new OptionSetValue(1)
                }]);
            }
            return new EntityCollection();
        });
        fake.OnCreate = e => { created.Add(e); return Guid.NewGuid(); };
        fake.OnDelete = (e, id) => deleted.Add((e, id));
        var prevCopyExec = fake.OnExecute!;
        fake.OnExecute = req =>
        {
            if (req is Microsoft.Xrm.Sdk.Messages.AssociateRequest) { associated++; return new Microsoft.Xrm.Sdk.Messages.AssociateResponse(); }
            return prevCopyExec(req);
        };

        var bundle = MakeBundle(fake);
        var copy = FieldSecurityMutation.Copy(bundle, srcId, "Copied FSP", null, includeMembers: false, null, CancellationToken.None);
        Assert.IsFalse(copy.IsError == true, Text(copy));
        Assert.AreEqual(1, Struct(copy).GetProperty("permissionsCopied").GetInt32());
        Assert.AreEqual(0, Struct(copy).GetProperty("membersCopied").GetInt32());
        Assert.AreEqual(0, associated);
        var copiedPerm = created.Single(e => e.LogicalName == "fieldpermission");
        Assert.AreEqual(1, copiedPerm.GetAttributeValue<OptionSetValue>("canreadunmasked").Value);

        var rmPayload = new JsonObject
        {
            ["permissions"] = new JsonArray(new JsonObject { ["entity_name"] = "contact", ["attribute_name"] = "devkit_ssn" })
        };
        var rm = FieldSecurityMutation.RemovePermissions(bundle, srcId, rmPayload, CancellationToken.None);
        Assert.IsFalse(rm.IsError == true, Text(rm));
        Assert.AreEqual(1, Struct(rm).GetProperty("removedCount").GetInt32());
        Assert.AreEqual(1, deleted.Count);
        Assert.AreEqual(("fieldpermission", permId), deleted.Single());
    }

    [TestMethod]
    public void EffectivePermissions_UsesRetrievePrincipalAttributePrivileges_AndSeparatesDirectVsTeamProfiles()
    {
        using var fake = new FakeSdkClient();
        var userId = Guid.NewGuid();
        var attrId = Guid.NewGuid();
        var directProfileId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var teamProfileId = Guid.NewGuid();

        fake.OnRetrieve = (entity, id, _) => new Entity(entity, id) { ["fullname"] = "Alice", ["domainname"] = "alice@contoso.com" };
        fake.OnExecute = req =>
        {
            if (req is RetrievePrincipalAttributePrivilegesRequest r)
            {
                Assert.AreEqual("systemuser", r.Principal.LogicalName);
                Assert.AreEqual(userId, r.Principal.Id);
                var ap = new AttributePrivilege(attrId, canCreate: 0, canRead: 4, canUpdate: 4);
                typeof(AttributePrivilege).GetProperty(nameof(AttributePrivilege.CanReadUnMasked))?.SetValue(ap, 1);
                return new RetrievePrincipalAttributePrivilegesResponse
                {
                    Results =
                    {
                        ["AttributePrivileges"] = new AttributePrivilegeCollection { ap }
                    }
                };
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "fieldsecurityprofile" && qe.LinkEntities.Any(l => l.LinkToEntityName == "systemuserprofiles"))
                return new EntityCollection([new Entity("fieldsecurityprofile", directProfileId) { ["name"] = "Direct FSP" }]);
            if (qe.EntityName == "team")
                return new EntityCollection([new Entity("team", teamId) { ["name"] = "Ops Team" }]);
            if (qe.EntityName == "fieldsecurityprofile" && qe.LinkEntities.Any(l => l.LinkToEntityName == "teamprofiles"))
                return new EntityCollection([new Entity("fieldsecurityprofile", teamProfileId) { ["name"] = "Team FSP" }]);
            return new EntityCollection();
        };

        var result = FieldSecurityInspection.ReadEffectivePermissions(MakeBundle(fake), userId, CancellationToken.None);
        Assert.IsFalse(result.IsError == true, Text(result));
        var json = Struct(result);
        Assert.AreEqual(1, json.GetProperty("effectivePrivilegeCount").GetInt32());
        var priv = json.GetProperty("effectivePrivileges")[0];
        Assert.AreEqual(attrId.ToString("D"), priv.GetProperty("attributeId").GetString());
        Assert.AreEqual(4, priv.GetProperty("canRead").GetInt32());
        Assert.AreEqual(1, priv.GetProperty("canReadUnmasked").GetInt32());
        Assert.AreEqual(1, json.GetProperty("directProfiles").GetArrayLength());
        Assert.AreEqual(1, json.GetProperty("teamProfiles").GetArrayLength());
    }

    [TestMethod]
    public async Task Undo_UnsupportedCanReadUnmaskedOrg_FallsBackWithoutEscalationAndReturnsPartial()
    {
        using var fake = new FakeSdkClient();
        var createdPerms = new List<Entity>();
        SetupAdminCheck(fake, _ => new EntityCollection());
        fake.OnCreate = e =>
        {
            if (e.LogicalName == "fieldpermission" && e.Attributes.ContainsKey("canreadunmasked"))
                throw new InvalidOperationException("Entity 'fieldpermission' doesn't contain attribute with Name = 'canreadunmasked'.");
            if (e.LogicalName == "fieldpermission") createdPerms.Add(e);
            return e.Id == Guid.Empty ? Guid.NewGuid() : e.Id;
        };

        var path = Path.Combine(_dir, "unmasked_v2.fieldsecurity.json");
        File.WriteAllText(path, TestBackupEnvelopeHelper.Wrap(
            "field_security",
            new
            {
                schemaVersion = 2,
                profileId = Guid.NewGuid(),
                name = "V2 Profile",
                permissions = new[]
                {
                    new { id = Guid.NewGuid(), entityName = "contact", attributeLogicalName = "devkit_ssn", canRead = 4, canCreate = 0, canUpdate = 0, canReadUnmasked = 3 }
                }
            },
            action: "delete",
            tool: "manage_admin",
            environmentHost: "test.crm.dynamics.com"));

        var undo = await FieldSecurityDelete.UndoAsync(MakeBundle(fake), path, () => Task.FromResult<string?>(_dir), CancellationToken.None);
        Assert.IsTrue(undo.IsError == true, Text(undo));
        StringAssert.StartsWith(Text(undo), "[Partial]");
        Assert.AreEqual(1, Struct(undo).GetProperty("unmaskedUnsupportedCount").GetInt32());
        Assert.AreEqual(1, createdPerms.Count);
        Assert.IsFalse(createdPerms[0].Attributes.ContainsKey("canreadunmasked"));
    }
}
