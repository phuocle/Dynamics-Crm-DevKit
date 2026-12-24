#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class RecordSharingTests
{
    private static readonly Guid RecordId = Guid.NewGuid();
    private static readonly Guid PrincipalId = Guid.NewGuid();

    [TestMethod]
    [DataRow("systemuser")]
    [DataRow("team")]
    public void Share_GrantsDefaultReadToExactRecipient(string principalType)
    {
        using var probe = new SharingProbe(principalType);
        var result = probe.Apply("share");

        AssertStatus(result, "shared");
        var grant = (GrantAccessRequest)probe.Changes.Single();
        Assert.AreEqual("account", grant.Target.LogicalName);
        Assert.AreEqual(RecordId, grant.Target.Id);
        Assert.AreEqual(principalType, grant.PrincipalAccess.Principal.LogicalName);
        Assert.AreEqual(PrincipalId, grant.PrincipalAccess.Principal.Id);
        Assert.AreEqual(AccessRights.ReadAccess, grant.PrincipalAccess.AccessMask);
    }

    [TestMethod]
    public void Share_ModifiesExistingDirectGrantWithoutRemovingRights()
    {
        using var probe = new SharingProbe("team")
        {
            ExistingShares = [Share("systemuser", AccessRights.DeleteAccess), Share("team", AccessRights.ReadAccess)]
        };
        var result = probe.Apply("share", ["write", " AppendTo ", "Read"]);

        AssertStatus(result, "shared");
        Assert.AreEqual("ReadAccess", result.StructuredContent!.Value.GetProperty("previousAccessRights").GetString());
        var modify = (ModifyAccessRequest)probe.Changes.Single();
        Assert.AreEqual(RecordId, modify.Target.Id);
        Assert.AreEqual("team", modify.PrincipalAccess.Principal.LogicalName);
        Assert.AreEqual(PrincipalId, modify.PrincipalAccess.Principal.Id);
        Assert.AreEqual(AccessRights.ReadAccess | AccessRights.WriteAccess | AccessRights.AppendToAccess, modify.PrincipalAccess.AccessMask);
    }

    [TestMethod]
    [DataRow("systemuser")]
    [DataRow("team")]
    public void Unshare_RevokesOnlyTheSelectedRecipient(string principalType)
    {
        using var probe = new SharingProbe(principalType)
        {
            ExistingShares = [Share("systemuser", AccessRights.ReadAccess), Share("team", AccessRights.ReadAccess)]
        };
        AssertStatus(probe.Apply("unshare"), "unshared");
        var revoke = (RevokeAccessRequest)probe.Changes.Single();
        Assert.AreEqual(RecordId, revoke.Target.Id);
        Assert.AreEqual(PrincipalId, revoke.Revokee.Id);
        Assert.AreEqual(principalType, revoke.Revokee.LogicalName);
    }

    [TestMethod]
    [DataRow("share", AccessRights.ReadAccess)]
    [DataRow("unshare", AccessRights.None)]
    public void Repeat_ReturnsNoChanges(string action, AccessRights existing)
    {
        using var probe = new SharingProbe("systemuser")
        {
            ExistingShares = existing == AccessRights.None ? [Share("team", AccessRights.ReadAccess)] : [Share("systemuser", existing)]
        };
        AssertStatus(probe.Apply(action), "no_changes");
        Assert.HasCount(0, probe.Changes);
    }

    [TestMethod]
    [DataRow("share", AccessRights.None, "ReadAccess")]
    [DataRow("unshare", AccessRights.ReadAccess, "None")]
    public void DryRun_ReadsCurrentGrantAndPreviewsWithoutMakingChanges(string action, AccessRights existing, string expectedRights)
    {
        using var probe = new SharingProbe("team")
        {
            ExistingShares = existing == AccessRights.None ? [] : [Share("team", existing)]
        };
        var result = probe.Apply(action, dryRun: true);
        AssertStatus(result, "not_executed");
        Assert.AreEqual(existing.ToString(), result.StructuredContent!.Value.GetProperty("previousAccessRights").GetString());
        Assert.AreEqual(expectedRights, result.StructuredContent.Value.GetProperty("requestedAccessRights").GetString());
        Assert.AreEqual(1, probe.ShareReads);
        Assert.HasCount(0, probe.Changes);
    }

    [TestMethod]
    public void ReadFailureOrExecutionGuard_PreventsGrant()
    {
        using var probe = new SharingProbe("systemuser") { FailShareRead = true };
        AssertError(probe.Apply("share"), "sharing read failed");
        probe.FailShareRead = false;
        Assert.IsTrue(probe.Apply("share", blockWrites: true).IsError == true);
        Assert.HasCount(0, probe.Changes);
    }

    [TestMethod]
    public void RejectsUnsupportedRightsAndInvalidRecipientBeforeReadingDataverse()
    {
        using var fake = new FakeSdkClient();
        CallToolResult Invoke(string? user, string? team, string[]? rights = null, string? record = null) =>
            RecordSharing.Apply(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false),
                "share", "account", record ?? RecordId.ToString(), user, team, rights);

        AssertError(Invoke(null, null), "exactly one");
        AssertError(Invoke(PrincipalId.ToString(), PrincipalId.ToString()), "exactly one");
        AssertError(Invoke(null, "bad-id"), "payload.team_id");
        AssertError(Invoke(PrincipalId.ToString(), null, record: Guid.Empty.ToString()), "record_id");
        AssertError(Invoke(PrincipalId.ToString(), null, []), "at least one right");
        AssertError(Invoke(PrincipalId.ToString(), null, ["Create"]), "Unsupported access right");
    }

    [TestMethod]
    public void RejectsOwnerUnknownRecipientAndOrganizationOwnedTable()
    {
        using var probe = new SharingProbe("team") { Owner = new EntityReference("team", PrincipalId) };
        AssertError(probe.Apply("share"), "owns this record");
        probe.RecipientExists = false;
        AssertError(probe.Apply("unshare"), "was not found");
        probe.Ownership = OwnershipTypes.OrganizationOwned;
        AssertError(probe.Apply("share"), "does not support record sharing");
        Assert.AreEqual(0, probe.ShareReads);
        Assert.HasCount(0, probe.Changes);
    }

    // ──────────────────────────────────────────────
    // DEVKIT-SHARING-001 — set_share / replace mode
    // ──────────────────────────────────────────────

    [TestMethod]
    public void SetShare_NarrowsDirectRightsViaModifyAccess_PreservingTeamEffectiveAccess()
    {
        using var probe = new SharingProbe("systemuser")
        {
            ExistingShares = [Share("systemuser", AccessRights.ReadAccess | AccessRights.WriteAccess)],
            // Simulates team membership still granting WriteAccess after direct share is narrowed to Read
            EffectiveRights = AccessRights.ReadAccess | AccessRights.WriteAccess
        };

        var result = probe.Apply("set_share", ["Read"]);

        AssertStatus(result, "updated");
        var json = result.StructuredContent!.Value;
        Assert.AreEqual("replace", json.GetProperty("mode").GetString());
        Assert.AreEqual("ReadAccess, WriteAccess", json.GetProperty("previousAccessRights").GetString());
        Assert.AreEqual("ReadAccess", json.GetProperty("directAccessRights").GetString());
        Assert.AreEqual("ReadAccess, WriteAccess", json.GetProperty("effectiveAccessRights").GetString());
        StringAssert.Contains(json.GetProperty("effectiveAccessNote").GetString(), "team");

        var modify = (ModifyAccessRequest)probe.Changes.Single();
        Assert.AreEqual(AccessRights.ReadAccess, modify.PrincipalAccess.AccessMask);
        Assert.AreEqual(PrincipalId, modify.PrincipalAccess.Principal.Id);
    }

    [TestMethod]
    public void Share_WithReplaceTrue_NarrowsExistingDirectGrant()
    {
        using var probe = new SharingProbe("systemuser")
        {
            ExistingShares = [Share("systemuser", AccessRights.ReadAccess | AccessRights.WriteAccess)],
            EffectiveRights = AccessRights.ReadAccess
        };

        var result = probe.Apply("share", ["Read"], replace: true);

        AssertStatus(result, "updated");
        var modify = (ModifyAccessRequest)probe.Changes.Single();
        Assert.AreEqual(AccessRights.ReadAccess, modify.PrincipalAccess.AccessMask);
    }

    [TestMethod]
    public void SetShare_GrantNew_UsesGrantAccessRequest()
    {
        using var probe = new SharingProbe("team") { ExistingShares = [], EffectiveRights = AccessRights.ReadAccess };
        var result = probe.Apply("set_share", ["Read"]);

        AssertStatus(result, "updated");
        var grant = (GrantAccessRequest)probe.Changes.Single();
        Assert.AreEqual(AccessRights.ReadAccess, grant.PrincipalAccess.AccessMask);
    }

    [TestMethod]
    [DataRow(new string[0])]
    [DataRow(new[] { "None" })]
    public void SetShare_EmptyOrNone_RevokesDirectAccess(string[] rights)
    {
        using var probe = new SharingProbe("systemuser")
        {
            ExistingShares = [Share("systemuser", AccessRights.ReadAccess)],
            EffectiveRights = AccessRights.None
        };

        var result = probe.Apply("set_share", rights);

        AssertStatus(result, "unshared");
        Assert.IsInstanceOfType<RevokeAccessRequest>(probe.Changes.Single());
    }

    [TestMethod]
    public void SetShare_RepeatAndDryRunAndValidation()
    {
        using var probe = new SharingProbe("systemuser")
        {
            ExistingShares = [Share("systemuser", AccessRights.ReadAccess)],
            EffectiveRights = AccessRights.ReadAccess
        };

        // Repeat with identical rights -> no_changes, 0 writes
        AssertStatus(probe.Apply("set_share", ["Read"]), "no_changes");
        Assert.HasCount(0, probe.Changes);

        // Dry-run narrowing -> not_executed, 0 writes
        probe.ExistingShares = [Share("systemuser", AccessRights.ReadAccess | AccessRights.WriteAccess)];
        AssertStatus(probe.Apply("set_share", ["Read"], dryRun: true), "not_executed");
        Assert.HasCount(0, probe.Changes);

        // Blocked writes -> error, 0 writes
        Assert.IsTrue(probe.Apply("set_share", ["Read"], blockWrites: true).IsError == true);
        Assert.HasCount(0, probe.Changes);

        // Missing access_rights or mixing None + Read rejected
        AssertError(probe.Apply("set_share", null), "access_rights is required");
        AssertError(probe.Apply("set_share", ["None", "Read"]), "Cannot combine 'None'");
    }

    private static PrincipalAccess Share(string principalType, AccessRights rights) =>
        new() { Principal = new EntityReference(principalType, PrincipalId), AccessMask = rights };

    private static void AssertStatus(CallToolResult result, string status)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(status, result.StructuredContent!.Value.GetProperty("status").GetString());
    }

    private static void AssertError(CallToolResult result, string message)
    {
        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), message);
    }

    private static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private sealed class SharingProbe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly string _principalType;

        internal List<OrganizationRequest> Changes { get; } = [];
        internal PrincipalAccess[] ExistingShares { get; set; } = [];
        internal int ShareReads { get; private set; }
        internal bool FailShareRead { get; set; }
        internal bool RecipientExists { get; set; } = true;
        internal OwnershipTypes Ownership { get; set; } = OwnershipTypes.UserOwned;
        internal EntityReference Owner { get; set; } = new("systemuser", Guid.NewGuid());
        internal AccessRights? EffectiveRights { get; set; }

        internal SharingProbe(string principalType)
        {
            _principalType = principalType;
            _fake.OnRetrieve = (name, id, columns) =>
            {
                Assert.AreEqual("account", name);
                Assert.AreEqual(RecordId, id);
                return new Entity(name, id) { ["ownerid"] = Owner };
            };
            _fake.OnRetrieveMultiple = query =>
            {
                var recipient = (QueryExpression)query;
                Assert.AreEqual(_principalType, recipient.EntityName);
                Assert.AreEqual(PrincipalId, recipient.Criteria.Conditions.Single().Values.Single());
                var nameColumn = _principalType == "systemuser" ? "fullname" : "name";
                return new EntityCollection(RecipientExists
                    ? [new Entity(_principalType, PrincipalId) { [nameColumn] = "Named recipient" }]
                    : []);
            };
            _fake.OnExecute = request =>
            {
                switch (request)
                {
                    case RetrieveAllEntitiesRequest:
                        return new RetrieveAllEntitiesResponse
                        {
                            Results =
                            {
                                ["EntityMetadata"] = new EntityMetadata[]
                                {
                                    new() { LogicalName = "account", SchemaName = "Account", OwnershipType = Ownership }
                                }
                            }
                        };
                    case RetrieveSharedPrincipalsAndAccessRequest read:
                        Assert.AreEqual(RecordId, read.Target.Id);
                        ShareReads++;
                        if (FailShareRead)
                            throw new InvalidOperationException("sharing read failed");
                        return new RetrieveSharedPrincipalsAndAccessResponse { Results = { ["PrincipalAccesses"] = ExistingShares } };
                    case RetrievePrincipalAccessRequest:
                        return new RetrievePrincipalAccessResponse
                        {
                            Results = { ["AccessRights"] = EffectiveRights ?? AccessRights.None }
                        };
                    default:
                        Changes.Add(request);
                        return new OrganizationResponse();
                }
            };
        }

        internal CallToolResult Apply(string action, string[]? rights = null, bool dryRun = false, bool blockWrites = false, bool replace = false) =>
            RecordSharing.Apply(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun || blockWrites),
                action, "account", RecordId.ToString(), _principalType == "systemuser" ? PrincipalId.ToString() : null,
                _principalType == "team" ? PrincipalId.ToString() : null, rights, replace);

        public void Dispose() => _fake.Dispose();
    }
}
