#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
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
public sealed class FieldSecurityMembershipTests
{
    [TestMethod]
    [DataRow("systemuser")]
    [DataRow("team")]
    public async Task PreviewAssignUnassignAndIdempotentCallsUseExactRelationship(string type)
    {
        using var probe = new Probe(type);
        var preview = Result(await probe.Call(true), "not_executed");
        Assert.IsFalse(preview.GetProperty("previousAssigned").GetBoolean());
        Assert.IsTrue(preview.GetProperty("requestedAssigned").GetBoolean());
        Assert.IsFalse(preview.GetProperty("currentAssigned").GetBoolean());
        Assert.HasCount(0, probe.Writes);
        Result(await probe.Call(true, live: true), "updated");
        Result(await probe.Call(true, live: true), "no_changes");
        Result(await probe.Call(false), "not_executed");
        var off = Result(await probe.Call(false, live: true), "updated");
        Assert.IsTrue(off.GetProperty("previousAssigned").GetBoolean());
        Assert.IsFalse(off.GetProperty("currentAssigned").GetBoolean());
        Result(await probe.Call(false, live: true), "no_changes");
        Assert.HasCount(2, probe.Writes);
        Assert.IsInstanceOfType<AssociateRequest>(probe.Writes[0]);
        Assert.IsInstanceOfType<DisassociateRequest>(probe.Writes[1]);
        Assert.AreEqual(probe.ProfileId, off.GetProperty("profileId").GetGuid());
        Assert.AreEqual(probe.PrincipalId, off.GetProperty("principalId").GetGuid());
        Assert.AreEqual("sandbox", off.GetProperty("env").GetString());
    }

    [TestMethod]
    public async Task ServerPolicyOverridesLiveAndNonAdministratorCannotWrite()
    {
        using var dry = new Probe("team", serverDryRun: true);
        Result(await dry.Call(true, live: true), "not_executed");
        Assert.HasCount(0, dry.Writes);
        using var denied = new Probe("systemuser") { Administrator = false };
        Assert.IsTrue((await denied.Call(true, live: true)).IsError);
        Assert.HasCount(0, denied.Writes);
    }

    [TestMethod]
    [DataRow(true, "Ordinary")]
    [DataRow(false, "System Administrator")]
    public async Task ProtectedProfileFailsBeforeReadingPrincipal(bool managed, string name)
    {
        using var probe = new Probe("team") { Managed = managed, ProfileName = name };
        Result(await probe.Call(true, live: true), "blocked_protected", true);
        Assert.AreEqual(0, probe.PrincipalReads);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow(false, "updated_readback_mismatch")]
    [DataRow(true, "updated_readback_failed")]
    public async Task UnverifiedWriteReturnsPartial(bool failReadback, string status)
    {
        using var probe = new Probe("team") { IgnoreWrite = true, FailReadback = failReadback };
        Result(await probe.Call(true, live: true), status, true);
        Assert.HasCount(1, probe.Writes);
    }

    [TestMethod]
    [DataRow("{}", null)]
    [DataRow("""{"user_id":"x"}""", null)]
    [DataRow("""{"team_id":null}""", null)]
    [DataRow("""{"user_id":"11111111-1111-1111-1111-111111111111","team_id":"22222222-2222-2222-2222-222222222222"}""", null)]
    [DataRow("""{"team_id":"11111111-1111-1111-1111-111111111111","dry_run":"false"}""", null)]
    [DataRow("""{"team_id":"00000000-0000-0000-0000-000000000000"}""", null)]
    [DataRow("""{"team_id":"11111111-1111-1111-1111-111111111111"}""", "not-guid")]
    public async Task RouterRejectsMalformedMembershipWithoutConnecting(string json, string? target)
    {
        var result = await new ManageAdminTool(null!).InvokeAsync(resource: "field_security", action: "assign",
            target: target ?? Guid.NewGuid().ToString(), payload: JsonNode.Parse(json)!.AsObject());
        Assert.IsTrue(result.IsError);
        Assert.DoesNotContain("Connection routing", result.StructuredContent!.Value.GetProperty("error").GetString()!);
    }

    [TestMethod]
    public async Task MissingPrincipalAndAssociationFaultAreErrors()
    {
        using var probe = new Probe("team") { MissingPrincipal = true };
        Assert.IsTrue((await probe.Call(true, true)).IsError);
        Assert.HasCount(0, probe.Writes);
        using var fault = new Probe("team") { WriteFault = true };
        Assert.IsTrue((await fault.Call(true, true)).IsError);
        Assert.HasCount(1, fault.Writes);
    }

    private static JsonElement Result(CallToolResult result, string status, bool error = false)
    {
        Assert.AreEqual(error, result.IsError == true, result.StructuredContent?.GetRawText());
        var data = result.StructuredContent!.Value;
        if (data.TryGetProperty("details", out var details)) data = details;
        Assert.AreEqual(status, data.GetProperty("status").GetString(), data.GetRawText());
        return data;
    }

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly ManageAdminTool _tool;
        private readonly string _type;
        private bool _assigned;
        internal Guid ProfileId { get; } = Guid.NewGuid();
        internal Guid PrincipalId { get; } = Guid.NewGuid();
        internal bool Administrator { get; init; } = true;
        internal bool Managed { get; init; }
        internal string ProfileName { get; init; } = "Ordinary";
        internal bool IgnoreWrite { get; init; }
        internal bool FailReadback { get; init; }
        internal bool MissingPrincipal { get; init; }
        internal bool WriteFault { get; init; }
        internal int PrincipalReads { get; private set; }
        internal List<OrganizationRequest> Writes { get; } = [];

        internal Probe(string type, bool serverDryRun = false)
        {
            _type = type;
            var connection = new ConnectionBundle("sandbox", _fake.Client, serverDryRun, null, _fake.Client, _fake.Client, null!, null!, null!);
            _tool = new ManageAdminTool(new Resolver(connection));
            _fake.OnRetrieve = (table, id, columns) =>
            {
                if (table == "fieldsecurityprofile")
                {
                    Assert.AreEqual(ProfileId, id);
                    return new Entity(table, id) { ["name"] = ProfileName, ["ismanaged"] = Managed };
                }
                Assert.AreEqual(_type, table);
                Assert.AreEqual(PrincipalId, id);
                PrincipalReads++;
                if (MissingPrincipal) throw new InvalidOperationException("Principal not found");
                return new Entity(table, id) { [type == "team" ? "name" : "fullname"] = "Test principal" };
            };
            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return new EntityCollection([new Entity("role") { ["name"] = Administrator ? "System Administrator" : "Basic User" }]);
                if (FailReadback && Writes.Count > 0) throw new InvalidOperationException("Readback failed");
                var membership = (QueryExpression)query;
                Assert.AreEqual(_type, membership.EntityName);
                Assert.AreEqual(1, membership.TopCount);
                Assert.AreEqual(PrincipalId, membership.Criteria.Conditions.Single().Values.Single());
                var link = membership.LinkEntities.Single();
                Assert.AreEqual(type == "team" ? "teamprofiles" : "systemuserprofiles", link.LinkToEntityName);
                Assert.AreEqual(ProfileId, link.LinkCriteria.Conditions.Single().Values.Single());
                return _assigned ? new EntityCollection([new Entity(_type, PrincipalId)]) : new EntityCollection();
            };
            _fake.OnExecute = request =>
            {
                if (request is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                var isAssign = request is AssociateRequest;
                var target = isAssign ? ((AssociateRequest)request).Target : ((DisassociateRequest)request).Target;
                var relation = isAssign ? ((AssociateRequest)request).Relationship : ((DisassociateRequest)request).Relationship;
                var records = isAssign ? ((AssociateRequest)request).RelatedEntities : ((DisassociateRequest)request).RelatedEntities;
                Assert.AreEqual("fieldsecurityprofile", target.LogicalName);
                Assert.AreEqual(ProfileId, target.Id);
                Assert.AreEqual(type == "team" ? "teamprofiles_association" : "systemuserprofiles_association", relation.SchemaName);
                Assert.AreEqual(PrincipalId, records.Single().Id);
                Assert.AreEqual(type, records.Single().LogicalName);
                Writes.Add(request);
                if (WriteFault) throw new InvalidOperationException("Write denied");
                if (!IgnoreWrite) _assigned = isAssign;
                return new OrganizationResponse();
            };
        }
        internal Task<CallToolResult> Call(bool assign, bool live = false) =>
            _tool.InvokeAsync(resource: "field_security", action: assign ? "assign" : "unassign", target: ProfileId.ToString(),
                payload: live ? new JsonObject { [_type == "team" ? "team_id" : "user_id"] = PrincipalId.ToString(), ["dry_run"] = false }
                    : new JsonObject { [_type == "team" ? "team_id" : "user_id"] = PrincipalId.ToString() });
        public void Dispose() => _fake.Dispose();
    }
    private sealed class Resolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
