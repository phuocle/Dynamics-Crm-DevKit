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
public sealed class ImportOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static EntityMetadata MakeAccountMeta()
    {
        var meta = new EntityMetadata { LogicalName = "account" };
        var name = new StringAttributeMetadata { LogicalName = "name", MaxLength = 10 };
        var desc = new MemoAttributeMetadata { LogicalName = "description", MaxLength = 10 };
        var emp = new IntegerAttributeMetadata { LogicalName = "numberofemployees", MinValue = 1, MaxValue = 100 };
        var ver = new BigIntAttributeMetadata { LogicalName = "versionnumber" };
        var dec = new DecimalAttributeMetadata { LogicalName = "creditlimit" };
        var rev = new MoneyAttributeMetadata { LogicalName = "revenue" };
        var dbl = new DoubleAttributeMetadata { LogicalName = "address1_latitude" };
        var flag = new BooleanAttributeMetadata { LogicalName = "donotemail" };
        var dt = new DateTimeAttributeMetadata { LogicalName = "createdon" };
        var gid = new UniqueIdentifierAttributeMetadata { LogicalName = "accountid" };
        var pick = new PicklistAttributeMetadata
        {
            LogicalName = "industrycode",
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new(new Label(new LocalizedLabel("Tech", 1033), new[] { new LocalizedLabel("Tech", 1033) }), 1),
                new(new Label(new LocalizedLabel("Retail", 1033), new[] { new LocalizedLabel("Retail", 1033) }), 2)
            })
        };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!
            .SetValue(meta, new AttributeMetadata[] { name, desc, emp, ver, dec, rev, dbl, flag, dt, gid, pick });
        return meta;
    }

    [TestMethod]
    public async Task RunAsync_CoversInvalidActionDataflowBlocksAndValidationErrors()
    {
        var fake = new FakeSdkClient();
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
        var bundle = MakeBundle(fake);

        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "bogus", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await ImportOperations.RunAsync(bundle, "create_dataflow", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await ImportOperations.RunAsync(bundle, "update_dataflow", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await ImportOperations.RunAsync(bundle, "refresh_dataflow", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);

        // ListMaps invalid page
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "list_maps", null, null, P("""{"page":0}"""), null, CancellationToken.None)).IsError == true);

        // Validate CSV exercising ValidateValueForAttribute across every attribute type + quoted CSV + BOM
        var csv = "\uFEFFname,description,numberofemployees,versionnumber,creditlimit,revenue,address1_latitude,donotemail,createdon,accountid,industrycode\r\n" +
                  "\"TooLongNameHere\",\"TooLongMemoHere\",999,notlong,notdec,notmoney,notdbl,maybe,notdate,notguid,999\r\n" +
                  "\"Good\",ok,50,123,12.5,100.0,1.2,yes,2026-01-01,00000000-0000-0000-0000-000000000001,Tech\r\n" +
                  "\"Low\",ok,0,1,1,1,1,false,2026-01-01,00000000-0000-0000-0000-000000000002,BadLabel\r\n";

        var valPayload = P($$"""{"csv_content": {{System.Text.Json.JsonSerializer.Serialize(csv)}}}""");
        var rVal = await ImportOperations.RunAsync(bundle, "validate", "account", null, valPayload, null, CancellationToken.None);
        Assert.IsNotNull(rVal);

        // Unterminated quote in CSV
        var rBadCsv = await ImportOperations.RunAsync(bundle, "validate", "account", null,
            P("""{"csv_content":"name\r\n\"unterminated"}"""), null, CancellationToken.None);
        Assert.IsTrue(rBadCsv.IsError == true);

        // Invalid mappings in replace_mappings
        var mapId = Guid.NewGuid().ToString("D");
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "replace_mappings", "account", mapId,
            P("""{"mappings":"not-array"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "replace_mappings", "account", mapId,
            P("""{"mappings":["not-obj"]}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "replace_mappings", "account", mapId,
            P("""{"mappings":[{"target_attribute_name":"name"}]}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "replace_mappings", "account", mapId,
            P("""{"mappings":[{"source_attribute_name":"a","process_code":1}]}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "replace_mappings", "account", mapId,
            P("""{"mappings":[{"source_attribute_name":"a","target_attribute_name":"b","process_code":99}]}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "replace_mappings", "account", mapId,
            P("""{"mappings":[{"source_attribute_name":"a","target_attribute_name":"b"},{"source_attribute_name":"a","target_attribute_name":"c"}]}"""), null, CancellationToken.None)).IsError == true);
    }

    [TestMethod]
    public async Task RunAsync_CoversUpdateDeleteStatusAndMapErrors()
    {
        var fake = new FakeSdkClient();
        fake.OnRetrieve = (entity, id, _) => new Entity(entity, id) { ["name"] = "Existing Map" };
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        var bundle = MakeBundle(fake, dryRun: true);

        var id = Guid.NewGuid().ToString("D");
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "update_map", null, "", P("""{"name":"x"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "delete_map", null, "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await ImportOperations.RunAsync(bundle, "status", null, "", P("""{}"""), null, CancellationToken.None)).IsError == true);

        var rStatus = await ImportOperations.RunAsync(bundle, "status", null, id, P("""{}"""), null, CancellationToken.None);
        Assert.IsNotNull(rStatus);

        var rUpdDry = await ImportOperations.RunAsync(bundle, "update_map", null, id, P("""{"name":"New Name","description":"d"}"""), null, CancellationToken.None);
        Assert.IsFalse(rUpdDry.IsError == true);

        var rDelDry = await ImportOperations.RunAsync(bundle, "delete_map", null, id, P("""{}"""), null, CancellationToken.None);
        Assert.IsFalse(rDelDry.IsError == true);
    }
}
