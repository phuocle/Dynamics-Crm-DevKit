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
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave28AdminBlocksTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task AuditConfig_ListPartitions_CoversNotSupportedAndNotImplemented()
    {
        var fake = new FakeSdkClient();
        fake.OnExecute = req => throw new NotSupportedException("not supported in test");
        var r1 = await AuditConfigurationOperations.RunAsync(MakeBundle(fake), "list_partitions", null, null, P("""{}"""), null, CancellationToken.None);
        Assert.IsNotNull(r1);

        fake.OnExecute = req => throw new NotImplementedException("not implemented in test");
        var r2 = await AuditConfigurationOperations.RunAsync(MakeBundle(fake), "list_partitions", null, null, P("""{}"""), null, CancellationToken.None);
        Assert.IsNotNull(r2);
    }

    [TestMethod]
    public async Task SearchIndex_Status_CoversFallbackProbe()
    {
        var fake = new FakeSdkClient();
        fake.OnExecute = _ => throw new InvalidOperationException("no sdk status");
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("organization", Guid.NewGuid()) { ["isexternalsearchindexenabled"] = true }
        });

        Assert.IsNotNull(await SearchIndexOperations.RunAsync(MakeBundle(fake), "status", null, null, P("""{}"""), null, CancellationToken.None));
    }

    [TestMethod]
    public async Task MaskingRule_Undo_CoversBindingRestoreAndMissingFields()
    {
        var ws = Path.Combine(Path.GetTempPath(), "devkit-mask-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        try
        {
            var fake = new FakeSdkClient();
            var userId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            fake.OnCreate = _ => Guid.NewGuid();
            fake.OnExecute = req => req is WhoAmIRequest
                ? new WhoAmIResponse { Results = { ["UserId"] = userId } }
                : new OrganizationResponse();
            fake.OnRetrieveMultiple = q => q is FetchExpression
                ? new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } })
                : new EntityCollection();

            var bundle = MakeBundle(fake);
            var ruleId = Guid.NewGuid();

            // Valid binding backup
            var validBak = Path.Combine(ws, "binding.json");
            await File.WriteAllTextAsync(validBak, $$"""
                {
                    "schemaVersion": 2,
                    "tool": "manage_admin",
                    "resource": "masking_rule",
                    "action": "unbind",
                    "data": {
                        "kind": "binding",
                        "binding": {
                            "uniqueName": "new_acct_ssn",
                            "entityName": "account",
                            "attributeLogicalName": "name",
                            "maskingRuleId": "{{ruleId:D}}"
                        }
                    }
                }
                """);
            Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "undo", null, null, null,
                P($$"""{"backup_path": {{System.Text.Json.JsonSerializer.Serialize(validBak)}}, "publish": false}"""),
                null, () => Task.FromResult<string?>(ws), CancellationToken.None));

            // Missing binding fields
            var badBak = Path.Combine(ws, "binding-bad.json");
            await File.WriteAllTextAsync(badBak, """
                {
                    "schemaVersion": 2,
                    "tool": "manage_admin",
                    "resource": "masking_rule",
                    "action": "unbind",
                    "data": {
                        "kind": "binding",
                        "binding": { "uniqueName": "new_x" }
                    }
                }
                """);
            Assert.IsTrue((await MaskingRuleOperations.RunAsync(bundle, "undo", null, null, null,
                P($$"""{"backup_path": {{System.Text.Json.JsonSerializer.Serialize(badBak)}}}"""),
                null, () => Task.FromResult<string?>(ws), CancellationToken.None)).IsError == true);
        }
        finally
        {
            try { Directory.Delete(ws, true); } catch { }
        }
    }

    [TestMethod]
    public async Task RoleMiscPrivilege_CoversDepthNoneValidInvalidAndMissing()
    {
        var fake = new FakeSdkClient();
        var rid = Guid.NewGuid();
        var buId = Guid.NewGuid();
        var privId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => new Entity("role", id)
        {
            ["name"] = "CustomRole",
            ["ismanaged"] = false,
            ["businessunitid"] = new EntityReference("businessunit", buId)
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression) return new EntityCollection();
            var qe = (QueryExpression)q;
            if (qe.EntityName == "privilege")
                return new EntityCollection(new List<Entity> { new("privilege", privId) { ["name"] = "prvExportToExcel" } });
            return new EntityCollection();
        };

        var dry = MakeBundle(fake, dryRun: true);
        Assert.IsNotNull(await RoleMiscPrivilegeOperations.HandleSetAsync(dry, rid.ToString("D"),
            P("""{"misc_privileges":[{"name":"prvExportToExcel","depth":"None"}]}"""), null, CancellationToken.None));
        Assert.IsNotNull(await RoleMiscPrivilegeOperations.HandleSetAsync(dry, rid.ToString("D"),
            P("""{"misc_privileges":[{"name":"prvExportToExcel","depth":"Organization"}]}"""), null, CancellationToken.None));
        Assert.IsTrue((await RoleMiscPrivilegeOperations.HandleSetAsync(dry, rid.ToString("D"),
            P("""{"misc_privileges":[{"name":"prvExportToExcel","depth":"BogusDepth"}]}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RoleMiscPrivilegeOperations.HandleSetAsync(dry, rid.ToString("D"),
            P("""{"misc_privileges":[{"name":"prvExportToExcel"}]}"""), null, CancellationToken.None)).IsError == true);
    }
}
