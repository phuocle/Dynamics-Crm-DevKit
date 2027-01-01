#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class ConnectionOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task RunAsync_CoversListDetailCreateUpdateDeleteValidation()
    {
        var fake = new FakeSdkClient();
        var cid = Guid.NewGuid();
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[]
                {
                    new EntityMetadata { LogicalName = "account", IsConnectionsEnabled = new BooleanManagedProperty(true) },
                    new EntityMetadata { LogicalName = "contact", IsConnectionsEnabled = new BooleanManagedProperty(true) }
                };
                return r;
            }
            if (req is RetrieveEntityRequest re)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = new EntityMetadata { LogicalName = re.LogicalName, IsConnectionsEnabled = new BooleanManagedProperty(true) };
                return r;
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (en, id, _) => new Entity("connection", id)
        {
            ["name"] = "Conn 1",
            ["record1id"] = new EntityReference("account", r1),
            ["record2id"] = new EntityReference("contact", r2),
            ["record1roleid"] = new EntityReference("connectionrole", roleId),
            ["record2roleid"] = new EntityReference("connectionrole", roleId),
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(1)
        };
        fake.OnRetrieveMultiple = q => ((QueryExpression)q).EntityName == "connection"
            ? new EntityCollection(new List<Entity>
            {
                new("connection", cid)
                {
                    ["record1id"] = new EntityReference("account", r1),
                    ["record2id"] = new EntityReference("contact", r2),
                    ["statecode"] = new OptionSetValue(0)
                }
            })
            : new EntityCollection();

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await ConnectionOperations.RunAsync(bundle, "bogus", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await ConnectionOperations.RunAsync(bundle, "list", null, null, P("""{"include_inactive":true}"""), null, CancellationToken.None));
        Assert.IsTrue((await ConnectionOperations.RunAsync(bundle, "detail", null, "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await ConnectionOperations.RunAsync(bundle, "detail", null, cid.ToString("D"), P("""{}"""), null, CancellationToken.None));

        Assert.IsTrue((await ConnectionOperations.RunAsync(bundle, "create", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await ConnectionOperations.RunAsync(dry, "create", null, null,
            P($$"""{"record1_entity":"account","record1_id":"{{r1:D}}","record2_entity":"contact","record2_id":"{{r2:D}}","record1_role_id":"{{roleId:D}}","record2_role_id":"{{roleId:D}}","effective_start":"2026-01-01","effective_end":"2026-12-31"}"""),
            null, CancellationToken.None));
        Assert.IsNotNull(await ConnectionOperations.RunAsync(dry, "update", null, cid.ToString("D"), P("""{"description":"updated"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await ConnectionOperations.RunAsync(dry, "delete", null, cid.ToString("D"), P("""{}"""), null, CancellationToken.None));
    }
}
