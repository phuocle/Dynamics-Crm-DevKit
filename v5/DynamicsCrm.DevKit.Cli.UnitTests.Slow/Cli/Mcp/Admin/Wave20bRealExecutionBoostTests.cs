#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class Wave20bRealExecutionBoostTests
{
    private const string ValidCriteria =
        "<fetch><entity name='account'><filter><condition attribute='createdon' operator='olderthan-x-years' value='2' /></filter></entity></fetch>";

    private static ConnectionBundle MakeBundle(FakeSdkClient fake)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static FakeSdkClient MakeAdminFake(Func<QueryExpression, EntityCollection>? qeHandler = null, Func<Guid, string, Entity>? retrieveHandler = null)
    {
        var fake = new FakeSdkClient();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var meta = new EntityMetadata { LogicalName = "account", IsRetentionEnabled = true };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "name" },
            new DateTimeAttributeMetadata { LogicalName = "createdon" }
        });
        fake.OnCreate = _ => Guid.NewGuid();
        fake.OnUpdate = _ => { };
        fake.OnDelete = (_, _) => { };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { meta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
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
    public async Task RetentionPolicy_SharePoint_RealExecutions()
    {
        var pid = Guid.NewGuid();
        var siteId = Guid.NewGuid();
        var locId = Guid.NewGuid();
        var fake = MakeAdminFake(retrieveHandler: (id, en) => en switch
        {
            "retentionconfig" => new Entity("retentionconfig", id)
            {
                ["name"] = "OldPolicy",
                ["entitylogicalname"] = "account",
                ["criteria"] = ValidCriteria,
                ["starttime"] = DateTime.UtcNow.AddDays(2),
                ["recurrence"] = "Daily",
                ["type"] = new OptionSetValue(1),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1)
            },
            "sharepointsite" => new Entity("sharepointsite", id)
            {
                ["name"] = "Site1",
                ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
                ["isdefault"] = false,
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1)
            },
            "sharepointdocumentlocation" => new Entity("sharepointdocumentlocation", id)
            {
                ["name"] = "Loc1",
                ["relativeurl"] = "account",
                ["parentsiteorlocation"] = new EntityReference("sharepointsite", siteId),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1)
            },
            _ => new Entity(en, id)
        });
        var bundle = MakeBundle(fake);

        Assert.IsNotNull(await RetentionPolicyOperations.RunAsync(bundle, "update", pid.ToString("D"), null,
            P("""{"name":"UpdatedPolicy","recurrence":"weekly"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await RetentionPolicyOperations.RunAsync(bundle, "suspend", pid.ToString("D"), null, P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await RetentionPolicyOperations.RunAsync(bundle, "delete", pid.ToString("D"), null, P("""{}"""), null, CancellationToken.None));

        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "sharepoint_site", "create", null,
            P("""{"name":"NewSite","absolute_url":"https://contoso.sharepoint.com/sites/new"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "sharepoint_site", "update", siteId.ToString("D"),
            P("""{"name":"Site1 Renamed","description":"updated"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "sharepoint_site", "delete", siteId.ToString("D"),
            P("""{}"""), null, CancellationToken.None));

        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "document_location", "create", null,
            P($$"""{"name":"NewLoc","relative_url":"leads","parent_id":"{{siteId:D}}","parent_type":"sharepointsite"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "document_location", "update", locId.ToString("D"),
            P("""{"name":"Loc1 Renamed","description":"updated"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "document_location", "delete", locId.ToString("D"),
            P("""{}"""), null, CancellationToken.None));
    }

    [TestMethod]
    public async Task ConnectionRole_MaskingRule_SystemJob_DuplicateRule_RealExecutions()
    {
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();
        var mId = Guid.NewGuid();
        var jId = Guid.NewGuid();
        var drId = Guid.NewGuid();

        var fake = MakeAdminFake(retrieveHandler: (id, en) => en switch
        {
            "connectionrole" => new Entity("connectionrole", id)
            {
                ["name"] = "RoleA",
                ["category"] = new OptionSetValue(1),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1),
                ["ismanaged"] = false
            },
            "maskingrule" => new Entity("maskingrule", id)
            {
                ["name"] = "new_ssn",
                ["displayname"] = "SSN",
                ["regularexpression"] = @"\d+",
                ["maskedcharacter"] = "*",
                ["ismanaged"] = false
            },
            "asyncoperation" => new Entity("asyncoperation", id)
            {
                ["name"] = "Custom Job",
                ["operationtype"] = new OptionSetValue(13),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(10)
            },
            "duplicaterule" => new Entity("duplicaterule", id)
            {
                ["name"] = "DupRule1",
                ["baseentityname"] = "account",
                ["matchingentityname"] = "account",
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(0)
            },
            _ => new Entity(en, id)
        });
        var bundle = MakeBundle(fake);

        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(bundle, "create", null,
            P("""{"name":"Champion","category":"sales","description":"d"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(bundle, "update", r1.ToString("D"),
            P("""{"name":"Champion2","description":"new"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(bundle, "associate_roles", r1.ToString("D"),
            P($$"""{"associated_role_id":"{{r2:D}}"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(bundle, "disassociate_roles", r1.ToString("D"),
            P($$"""{"associated_role_id":"{{r2:D}}"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(bundle, "delete", r1.ToString("D"),
            P("""{}"""), null, CancellationToken.None));

        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "create", null, null, null,
            P("""{"unique_name":"new_tax","display_name":"Tax ID","regular_expression":"\\d+","masked_character":"#"}"""), null, null, CancellationToken.None));
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "update", mId.ToString("D"), null, null,
            P("""{"display_name":"SSN Updated","description":"new"}"""), null, null, CancellationToken.None));
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "delete", mId.ToString("D"), null, null,
            P("""{}"""), null, null, CancellationToken.None));

        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(bundle, "pause", jId.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(bundle, "cancel", jId.ToString("D"), P("""{}"""), null, CancellationToken.None));

        Assert.IsNotNull(await DuplicateRuleOperations.RunAsync(bundle, "update", drId.ToString("D"), "DupRule2", null,
            P("""{"description":"updated"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await DuplicateRuleOperations.RunAsync(bundle, "delete", drId.ToString("D"), null, null,
            P("""{}"""), null, CancellationToken.None));
    }
}
