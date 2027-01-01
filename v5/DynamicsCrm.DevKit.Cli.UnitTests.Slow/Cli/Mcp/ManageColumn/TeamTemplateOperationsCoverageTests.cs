#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageColumn;

[TestClass]
public sealed class TeamTemplateOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static EntityMetadata MakeAccountMeta(bool autoAccess = true)
    {
        var m = new EntityMetadata { LogicalName = "account", AutoCreateAccessTeams = autoAccess };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(m, (int?)1);
        return m;
    }

    [TestMethod]
    public async Task RunAsync_CoversListDetailCreateUpdateDeleteAndGuards()
    {
        var fake = new FakeSdkClient();
        var tid = Guid.NewGuid();
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { MakeAccountMeta() };
                return r;
            }
            if (req is RetrieveEntityRequest)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = MakeAccountMeta();
                return r;
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (_, id, _) => new Entity("teamtemplate", id)
        {
            ["teamtemplatename"] = "Sales Access",
            ["objecttypecode"] = 1,
            ["defaultaccessrightsmask"] = 3
        };
        fake.OnRetrieveMultiple = q => ((QueryExpression)q).EntityName == "teamtemplate"
            ? new EntityCollection(new List<Entity>
            {
                new("teamtemplate", tid) { ["teamtemplatename"] = "Sales Access", ["objecttypecode"] = 1, ["defaultaccessrightsmask"] = 3 }
            })
            : new EntityCollection();

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await TeamTemplateOperations.RunAsync(bundle, "bogus", "account", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await TeamTemplateOperations.RunAsync(bundle, "list", "account", null, P("""{"name_filter":"Sales"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamTemplateOperations.RunAsync(bundle, "detail", null, null, P($$"""{"team_template_id":"{{tid:D}}"}"""), null, CancellationToken.None));
        Assert.IsTrue((await TeamTemplateOperations.RunAsync(bundle, "detail", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);

        Assert.IsTrue((await TeamTemplateOperations.RunAsync(bundle, "create", "", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await TeamTemplateOperations.RunAsync(dry, "create", "account", "NewTpl", P("""{"access_rights":["Read","Write"],"description":"d"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamTemplateOperations.RunAsync(dry, "update", null, null, P($$"""{"team_template_id":"{{tid:D}}","name":"Renamed","access_rights":["Read"]}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamTemplateOperations.RunAsync(dry, "delete", null, null, P($$"""{"team_template_id":"{{tid:D}}"}"""), null, CancellationToken.None));
    }
}
