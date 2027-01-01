#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageColumn;

[TestClass]
public sealed class Wave18ChoiceAndDupDetectTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void ChoiceExtended_RunUpdateStateLabels_CoversValidationAndDryRun()
    {
        var fake = new FakeSdkClient();
        var stateAttr = new StateAttributeMetadata
        {
            LogicalName = "statecode",
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new StateOptionMetadata { Value = 0, Label = new Label(new LocalizedLabel("Active", 1033), new[] { new LocalizedLabel("Active", 1033) }) },
                new StateOptionMetadata { Value = 1, Label = new Label(new LocalizedLabel("Inactive", 1033), new[] { new LocalizedLabel("Inactive", 1033) }) }
            })
        };
        var meta = new EntityMetadata { LogicalName = "account" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, new AttributeMetadata[] { stateAttr });
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { meta };
                return r;
            }
            if (req is RetrieveAttributeRequest)
            {
                var r = new RetrieveAttributeResponse();
                r.Results["AttributeMetadata"] = stateAttr;
                return r;
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = q => ((QueryExpression)q).EntityName == "organization"
            ? new EntityCollection(new List<Entity> { new("organization") { ["languagecode"] = 1033 } })
            : new EntityCollection();

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue(ChoiceExtendedOperations.RunUpdateStateLabels(bundle, "", "statecode", null, P("""{}"""), CancellationToken.None).IsError == true);
        Assert.IsTrue(ChoiceExtendedOperations.RunUpdateStateLabels(bundle, "account", "statuscode", null, P("""{}"""), CancellationToken.None).IsError == true);
        Assert.IsTrue(ChoiceExtendedOperations.RunUpdateStateLabels(bundle, "account", "statecode", null, P("""{"state_labels":[]}"""), CancellationToken.None).IsError == true);
        Assert.IsTrue(ChoiceExtendedOperations.RunUpdateStateLabels(bundle, "account", "statecode", null, P("""{"state_labels":[{"value":99,"label":"Bad"}]}"""), CancellationToken.None).IsError == true);
        Assert.IsTrue(ChoiceExtendedOperations.RunUpdateStateLabels(bundle, "account", "statecode", null, P("""{"state_labels":[{"value":0,"label":"A","lcid":1033},{"value":0,"label":"B","lcid":1033}]}"""), CancellationToken.None).IsError == true);
        Assert.IsFalse(ChoiceExtendedOperations.RunUpdateStateLabels(dry, "account", "statecode", null, P("""{"state_labels":[{"value":0,"label":"Open","lcid":1033}]}"""), CancellationToken.None).IsError == true);
    }

    [TestMethod]
    public async Task DuplicateDetection_RunAsync_CoversInvalidActionRetrieveAndBulkDetect()
    {
        var fake = new FakeSdkClient();
        var rid = Guid.NewGuid();
        var jid = Guid.NewGuid();
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { new EntityMetadata { LogicalName = "account" } };
                return r;
            }
            if (req is RetrieveEntityRequest)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = new EntityMetadata { LogicalName = "account" };
                return r;
            }
            if (req is RetrieveDuplicatesRequest)
            {
                var r = new RetrieveDuplicatesResponse();
                r.Results["DuplicateCollection"] = new EntityCollection(new List<Entity> { new("account", rid) { ["name"] = "Dup" } });
                return r;
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (_, id, _) => new Entity("asyncoperation", id)
        {
            ["name"] = "Dup Job",
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(30)
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>());

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await DuplicateDetectionOperations.RunAsync(bundle, "bogus", "account", null, P("""{}"""), CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await DuplicateDetectionOperations.RunAsync(bundle, "retrieve", "account", rid.ToString("D"), P("""{}"""), CancellationToken.None));
        Assert.IsNotNull(await DuplicateDetectionOperations.RunAsync(bundle, "retrieve", "account", null, P("""{"fields_json":"{\"name\":\"Contoso\"}"}"""), CancellationToken.None));
        Assert.IsNotNull(await DuplicateDetectionOperations.RunAsync(dry, "bulk_detect", "account", null, P("""{"fetchxml":"<fetch><entity name='account'><filter><condition attribute='statecode' operator='eq' value='0'/></filter></entity></fetch>","job_name":"Detect Job"}"""), CancellationToken.None));
        Assert.IsNotNull(await DuplicateDetectionOperations.RunAsync(bundle, "bulk_detect", "account", null, P("""{"fetchxml":"<broken"}"""), CancellationToken.None));
        Assert.IsNotNull(await DuplicateDetectionOperations.RunAsync(bundle, "results", "account", jid.ToString("D"), P($$"""{"job_id":"{{jid:D}}"}"""), CancellationToken.None));
    }
}
