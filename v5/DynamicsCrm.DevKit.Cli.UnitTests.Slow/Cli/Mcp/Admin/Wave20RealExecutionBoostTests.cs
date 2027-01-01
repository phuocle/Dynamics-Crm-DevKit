#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class Wave20RealExecutionBoostTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static FakeSdkClient MakeAdminFake(Func<QueryExpression, EntityCollection>? qeHandler = null, Func<Guid, string, Entity>? retrieveHandler = null)
    {
        var fake = new FakeSdkClient();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        fake.OnCreate = _ => Guid.NewGuid();
        fake.OnUpdate = _ => { };
        fake.OnDelete = (_, _) => { };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieve = (en, id, _) => retrieveHandler != null ? retrieveHandler(id, en) : new Entity(en, id);
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            if (q is QueryExpression qe && qeHandler != null)
                return qeHandler(qe);
            return new EntityCollection();
        };
        return fake;
    }

    [TestMethod]
    public async Task ServiceEndpoint_RealUpdateAndRegister_WebhookAndServiceBus()
    {
        var epId = Guid.NewGuid();
        var fake = MakeAdminFake(
            qeHandler: qe => qe.EntityName == "sdkmessageprocessingstep"
                ? new EntityCollection()
                : new EntityCollection(),
            retrieveHandler: (id, en) => new Entity("serviceendpoint", id)
            {
                ["name"] = "OldHook",
                ["description"] = "old",
                ["contract"] = new OptionSetValue(8), // Webhook
                ["url"] = "https://hooks.example.com/old",
                ["authtype"] = new OptionSetValue(4), // WebhookKey
                ["ismanaged"] = false
            });
        var bundle = MakeBundle(fake);

        Assert.IsNotNull(await ServiceEndpointOperations.RunAsync(bundle, "update", epId.ToString("D"),
            P("""{"name":"NewHook","description":"new","url":"https://hooks.example.com/new","auth_type":"webhook_key","auth_value":"secret123"}"""),
            null, CancellationToken.None));

        Assert.IsNotNull(await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"BrandNewHook","contract":"webhook","url":"https://hooks.example.com/v2","auth_type":"webhook_key","auth_value":"secret456"}"""),
            null, CancellationToken.None));

        Assert.IsNotNull(await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"BrandNewSB","contract":"queue","namespace_address":"sb://ns.servicebus.windows.net/","path":"orders","auth_type":"sas_key","sas_key_name":"policy","sas_key":"keyvalue"}"""),
            null, CancellationToken.None));

        // Managed endpoint blocked on update
        fake.OnRetrieve = (en, id, _) => new Entity("serviceendpoint", id) { ["name"] = "ManagedEP", ["ismanaged"] = true, ["contract"] = new OptionSetValue(8) };
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "update", epId.ToString("D"),
            P("""{"name":"TryChange"}"""), null, CancellationToken.None)).IsError == true);
    }

    [TestMethod]
    public async Task Currency_RealCreateUpdateAndSetRate()
    {
        var baseId = Guid.NewGuid();
        var eurId = Guid.NewGuid();
        var fake = MakeAdminFake(
            qeHandler: qe => qe.EntityName == "organization"
                ? new EntityCollection(new List<Entity> { new("organization") { ["basecurrencyid"] = new EntityReference("transactioncurrency", baseId) } })
                : new EntityCollection(),
            retrieveHandler: (id, en) => new Entity("transactioncurrency", id)
            {
                ["isocurrencycode"] = id == baseId ? "USD" : "EUR",
                ["currencyname"] = id == baseId ? "US Dollar" : "Euro",
                ["currencysymbol"] = id == baseId ? "$" : "€",
                ["currencyprecision"] = 2,
                ["exchangerate"] = id == baseId ? 1.0m : 0.92m,
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1)
            });
        var bundle = MakeBundle(fake);

        Assert.IsNotNull(await CurrencyOperations.RunAsync(bundle, "create", null,
            P("""{"iso_code":"GBP","name":"British Pound","symbol":"£","precision":2,"exchange_rate":0.79}"""),
            null, CancellationToken.None));
        Assert.IsNotNull(await CurrencyOperations.RunAsync(bundle, "update", eurId.ToString("D"),
            P("""{"name":"Euro Zone","symbol":"EUR","precision":3}"""),
            null, CancellationToken.None));
        Assert.IsNotNull(await CurrencyOperations.RunAsync(bundle, "set_rate", eurId.ToString("D"),
            P("""{"exchange_rate":0.95}"""),
            null, CancellationToken.None));
    }

    [TestMethod]
    public async Task Queue_RealCreateUpdateDeleteAndMembers()
    {
        var qid = Guid.NewGuid();
        var uid = Guid.NewGuid();
        var fake = MakeAdminFake(
            qeHandler: qe => qe.EntityName == "systemuser"
                ? new EntityCollection(new List<Entity> { new("systemuser", uid) { ["fullname"] = "Alice" } })
                : new EntityCollection(),
            retrieveHandler: (id, en) => new Entity(en, id)
            {
                ["name"] = "Private Q",
                ["queueviewtype"] = new OptionSetValue(1),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1)
            });
        var bundle = MakeBundle(fake);

        Assert.IsNotNull(await QueueOperations.RunAsync(bundle, "create", null,
            P("""{"name":"Tier 2 Queue","queue_view_type":"private","description":"escalations"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await QueueOperations.RunAsync(bundle, "update", qid.ToString("D"),
            P("""{"name":"Tier 2 Updated","description":"new desc"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await QueueOperations.RunAsync(bundle, "add_member", qid.ToString("D"),
            P($$"""{"user_id":"{{uid:D}}"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await QueueOperations.RunAsync(bundle, "remove_member", qid.ToString("D"),
            P($$"""{"user_id":"{{uid:D}}"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await QueueOperations.RunAsync(bundle, "delete", qid.ToString("D"),
            P("""{}"""), null, CancellationToken.None));
    }

    [TestMethod]
    public async Task BusinessUnit_Team_Hierarchy_RealExecutions()
    {
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var posId = Guid.NewGuid();
        var tid = Guid.NewGuid();
        var uid = Guid.NewGuid();
        var orgId = Guid.NewGuid();

        var fake = MakeAdminFake(
            qeHandler: qe => qe.EntityName switch
            {
                "businessunit" => new EntityCollection(new List<Entity> { new("businessunit", rootId) { ["name"] = "Root" } }),
                "organization" => new EntityCollection(new List<Entity>
                {
                    new("organization", orgId)
                    {
                        ["ishierarchicalsecuritymodelenabled"] = false,
                        ["usepositionhierarchy"] = false,
                        ["maxdepthforhierarchicalsecuritymodel"] = 2
                    }
                }),
                "systemuser" => new EntityCollection(new List<Entity> { new("systemuser", uid) { ["fullname"] = "Bob" } }),
                _ => new EntityCollection()
            },
            retrieveHandler: (id, en) => en switch
            {
                "businessunit" => new Entity("businessunit", id)
                {
                    ["name"] = id == rootId ? "Root" : "Child",
                    ["isdisabled"] = false,
                    ["parentbusinessunitid"] = id == rootId ? null : new EntityReference("businessunit", rootId)
                },
                "team" => new Entity("team", id) { ["name"] = "Sales", ["teamtype"] = new OptionSetValue(0), ["isdefault"] = false },
                "position" => new Entity("position", id) { ["name"] = "VP" },
                _ => new Entity(en, id)
            });
        var bundle = MakeBundle(fake);

        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(bundle, "create", null,
            P($$"""{"name":"EMEA","parent_id":"{{rootId:D}}","description":"d","cost_center":"CC"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(bundle, "update", childId.ToString("D"),
            P("""{"name":"Child Renamed","division_name":"Div","website_url":"https://example.com","email":"a@b.com"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(bundle, "set_parent", childId.ToString("D"),
            P($$"""{"parent_id":"{{rootId:D}}"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(bundle, "disable", childId.ToString("D"),
            P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(bundle, "enable", childId.ToString("D"),
            P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(bundle, "delete", childId.ToString("D"),
            P("""{}"""), null, CancellationToken.None));

        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "create", null,
            P($$"""{"name":"NewTeam","business_unit_id":"{{rootId:D}}","administrator_id":"{{uid:D}}","team_type":"owner"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "update", tid.ToString("D"),
            P("""{"name":"Sales2","description":"d"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "add_members", tid.ToString("D"),
            P($$"""{"user_ids":["{{uid:D}}"]}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "remove_members", tid.ToString("D"),
            P($$"""{"user_ids":["{{uid:D}}"]}"""), null, CancellationToken.None));

        Assert.IsNotNull(await HierarchyOperations.RunAsync(bundle, "create_position", null,
            P("""{"name":"Director","description":"d"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await HierarchyOperations.RunAsync(bundle, "update_position", posId.ToString("D"),
            P("""{"name":"SVP","description":"new"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await HierarchyOperations.RunAsync(bundle, "assign_position", posId.ToString("D"),
            P($$"""{"user_id":"{{uid:D}}"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await HierarchyOperations.RunAsync(bundle, "set_model", null,
            P("""{"enabled":true,"model":"position","max_depth":4}"""), null, CancellationToken.None));
    }
}
