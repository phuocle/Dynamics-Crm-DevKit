#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave36HighYieldBlocksTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task TeamMembership_Update_CoversAllFieldsNoChangesDryRunAndExecute()
    {
        var teamId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var buId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();

        var fake = new FakeSdkClient();
        fake.OnUpdate = _ => { };
        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = userId } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) => new Entity("team", id)
        {
            ["teamid"] = id,
            ["name"] = "OldTeam",
            ["description"] = "OldDesc",
            ["administratorid"] = new EntityReference("systemuser", userId),
            ["businessunitid"] = new EntityReference("businessunit", Guid.NewGuid()),
            ["teamtype"] = new OptionSetValue(0),
            ["isdefault"] = false
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            var qe = (QueryExpression)q;
            if (qe.EntityName == "team")
                return new EntityCollection(new List<Entity>
                {
                    new("team", teamId)
                    {
                        ["teamid"] = teamId,
                        ["name"] = "OldTeam",
                        ["description"] = "OldDesc",
                        ["administratorid"] = new EntityReference("systemuser", userId),
                        ["businessunitid"] = new EntityReference("businessunit", Guid.NewGuid()),
                        ["teamtype"] = new OptionSetValue(0),
                        ["isdefault"] = false
                    }
                });
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        // Invalid fields
        Assert.IsTrue((await TeamMembershipOperations.RunAsync(bundle, "update", teamId.ToString("D"), P("""{"name":"   "}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await TeamMembershipOperations.RunAsync(bundle, "update", teamId.ToString("D"), P("""{"administrator_id":"bad"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await TeamMembershipOperations.RunAsync(bundle, "update", teamId.ToString("D"), P("""{"business_unit_id":"bad"}"""), null, CancellationToken.None)).IsError == true);

        // No changes
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "update", teamId.ToString("D"), P("""{"name":"OldTeam","description":"OldDesc"}"""), null, CancellationToken.None));

        // Dry-run all fields changed
        var allPayload = P($$"""{"name":"NewTeam","description":"NewDesc","administrator_id":"{{adminId:D}}","business_unit_id":"{{buId:D}}"}""");
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(dry, "update", teamId.ToString("D"), allPayload, null, CancellationToken.None));

        // Real execute all fields changed
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "update", teamId.ToString("D"), allPayload, null, CancellationToken.None));
    }

    [TestMethod]
    public async Task CurrencyOperations_SetRate_CoversBaseBlockedNoChangesAndDryRun()
    {
        var baseId = Guid.NewGuid();
        var eurId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("transactioncurrency", id)
        {
            ["transactioncurrencyid"] = id,
            ["isocurrencycode"] = id == baseId ? "USD" : "EUR",
            ["currencyname"] = id == baseId ? "US Dollar" : "Euro",
            ["currencysymbol"] = id == baseId ? "$" : "€",
            ["currencyprecision"] = 2,
            ["exchangerate"] = id == baseId ? 1.0m : 0.85m
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "organization")
                return new EntityCollection(new List<Entity>
                {
                    new("organization", Guid.NewGuid()) { ["basecurrencyid"] = new EntityReference("transactioncurrency", baseId) }
                });
            if (qe.EntityName == "transactioncurrency")
                return new EntityCollection(new List<Entity>
                {
                    new("transactioncurrency", baseId) { ["transactioncurrencyid"] = baseId, ["isocurrencycode"] = "USD", ["currencyname"] = "US Dollar", ["currencysymbol"] = "$", ["currencyprecision"] = 2, ["exchangerate"] = 1.0m },
                    new("transactioncurrency", eurId) { ["transactioncurrencyid"] = eurId, ["isocurrencycode"] = "EUR", ["currencyname"] = "Euro", ["currencysymbol"] = "€", ["currencyprecision"] = 2, ["exchangerate"] = 0.85m }
                });
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        // Base currency blocked
        Assert.IsTrue((await CurrencyOperations.RunAsync(bundle, "set_rate", baseId.ToString("D"), P("""{"exchange_rate":1.2}"""), null, CancellationToken.None)).IsError == true);
        // Same rate (no changes)
        Assert.IsNotNull(await CurrencyOperations.RunAsync(bundle, "set_rate", eurId.ToString("D"), P("""{"exchange_rate":0.85}"""), null, CancellationToken.None));
        // Dry-run changed rate
        Assert.IsNotNull(await CurrencyOperations.RunAsync(dry, "set_rate", eurId.ToString("D"), P("""{"exchange_rate":0.92}"""), null, CancellationToken.None));
    }

    [TestMethod]
    public async Task FieldSecurityDelete_UndoAsync_CoversInvalidUnmaskedLegacyDryRunAndRestore()
    {
        var ws = Path.Combine(Path.GetTempPath(), "devkit-fsp-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        try
        {
            var profileId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var fake = new FakeSdkClient();
            fake.OnCreate = _ => profileId;
            fake.OnExecute = req => req is WhoAmIRequest
                ? new WhoAmIResponse { Results = { ["UserId"] = userId } }
                : new OrganizationResponse();
            fake.OnRetrieveMultiple = q => q is FetchExpression
                ? new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } })
                : new EntityCollection();

            Task<string?> GetWs() => Task.FromResult<string?>(ws);

            // 1. Invalid canReadUnmasked code
            var badPath = Path.Combine(ws, "bad.fieldsecurityprofile.json");
            await File.WriteAllTextAsync(badPath, $$"""
                {
                    "schemaVersion": 2,
                    "tool": "manage_admin",
                    "resource": "field_security",
                    "action": "delete",
                    "environmentHost": "test.crm.dynamics.com",
                    "data": {
                        "profile": { "id": "{{profileId:D}}", "name": "TestFsp", "description": "d" },
                        "permissions": [
                            { "entityName": "account", "attributeLogicalName": "name", "canRead": 4, "canCreate": 0, "canUpdate": 0, "canReadUnmasked": 99 }
                        ],
                        "users": [],
                        "teams": []
                    }
                }
                """);
            Assert.IsTrue((await FieldSecurityDelete.UndoAsync(MakeBundle(fake), badPath, GetWs, CancellationToken.None)).IsError == true);

            // 2. Legacy missing canReadUnmasked (dry-run + real restore)
            var legacyPath = Path.Combine(ws, "legacy.fieldsecurityprofile.json");
            await File.WriteAllTextAsync(legacyPath, $$"""
                {
                    "schemaVersion": 2,
                    "tool": "manage_admin",
                    "resource": "field_security",
                    "action": "delete",
                    "environmentHost": "test.crm.dynamics.com",
                    "data": {
                        "profile": { "id": "{{profileId:D}}", "name": "TestFspLegacy", "description": "d" },
                        "permissions": [
                            { "entityName": "account", "attributeLogicalName": "name", "canRead": 4, "canCreate": 0, "canUpdate": 0 }
                        ],
                        "users": ["{{userId:D}}"],
                        "teams": []
                    }
                }
                """);
            Assert.IsNotNull(await FieldSecurityDelete.UndoAsync(MakeBundle(fake, dryRun: true), legacyPath, GetWs, CancellationToken.None));
            Assert.IsNotNull(await FieldSecurityDelete.UndoAsync(MakeBundle(fake), legacyPath, GetWs, CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(ws)) Directory.Delete(ws, true);
        }
    }
}
