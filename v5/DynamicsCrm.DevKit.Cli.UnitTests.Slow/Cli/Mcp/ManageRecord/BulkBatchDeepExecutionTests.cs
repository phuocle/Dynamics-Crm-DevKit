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
using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class BulkBatchDeepExecutionTests
{
    private static EntityMetadata MakeAccountMeta()
    {
        var meta = new EntityMetadata { LogicalName = "account" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(meta, "accountid");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "name" },
            new StringAttributeMetadata { LogicalName = "accountnumber" },
            new StateAttributeMetadata { LogicalName = "statecode" },
            new StatusAttributeMetadata { LogicalName = "statuscode" }
        });
        return meta;
    }

    private static FakeSdkClient MakeFake()
    {
        var fake = new FakeSdkClient();
        var meta = MakeAccountMeta();
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { meta, new EntityMetadata { LogicalName = "contact" } };
                return r;
            }
            if (req is RetrieveEntityRequest re)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = re.LogicalName == "account" ? meta : new EntityMetadata { LogicalName = re.LogicalName };
                return r;
            }
            if (req is ExecuteMultipleRequest emr)
            {
                var resp = new ExecuteMultipleResponse();
                var items = new ExecuteMultipleResponseItemCollection();
                for (var i = 0; i < emr.Requests.Count; i++)
                {
                    items.Add(i == 1
                        ? new ExecuteMultipleResponseItem { RequestIndex = i, Fault = new OrganizationServiceFault { Message = "Row 1 fault" } }
                        : new ExecuteMultipleResponseItem { RequestIndex = i, Response = new UpdateResponse() });
                }
                resp.Results["Responses"] = items;
                resp.Results["IsFaulted"] = true;
                return resp;
            }
            return new OrganizationResponse();
        };
        return fake;
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task BulkBatch_RealExecuteMultiple_CoversUpdateSetStateAssignAssociateDisassociate()
    {
        var bundle = MakeBundle(MakeFake());
        var dry = MakeBundle(MakeFake(), dryRun: true);
        var id1 = Guid.NewGuid().ToString("D");
        var id2 = Guid.NewGuid().ToString("D");
        var relId = Guid.NewGuid().ToString("D");
        var ownerId = Guid.NewGuid().ToString("D");

        // update_only: dry run + real ExecuteMultiple with partial fault
        var updPayload = P($$"""{"records":[{"id":"{{id1}}","name":"A","row_version":"123"},{"id":"{{id2}}","name":"B"}]}""");
        Assert.IsNotNull(await BulkBatchOperations.UpdateOnlyAsync(dry, "account", updPayload, null, CancellationToken.None));
        Assert.IsNotNull(await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", updPayload, null, CancellationToken.None));

        // set_state: dry run + real ExecuteMultiple
        var statePayload = P($$"""{"records":[{"id":"{{id1}}","statecode":1,"statuscode":2},{"id":"{{id2}}","statecode":0,"statuscode":1}]}""");
        Assert.IsNotNull(await BulkBatchOperations.SetStateAsync(dry, "account", statePayload, null, CancellationToken.None));
        Assert.IsNotNull(await BulkBatchOperations.SetStateAsync(bundle, "account", statePayload, null, CancellationToken.None));

        // assign: dry run + real ExecuteMultiple
        var assignPayload = P($$"""{"owner_id":"{{ownerId}}","owner_type":"systemuser","records":[{"id":"{{id1}}"},{"id":"{{id2}}"} ]}""");
        Assert.IsNotNull(await BulkBatchOperations.AssignAsync(dry, "account", assignPayload, null, CancellationToken.None));
        Assert.IsNotNull(await BulkBatchOperations.AssignAsync(bundle, "account", assignPayload, null, CancellationToken.None));

        // associate & disassociate: dry run + real ExecuteMultiple
        var assocPayload = P($$"""
            {
                "relationship": "contact_customer_accounts",
                "related_entity": "contact",
                "items": [
                    {"id": "{{id1}}", "related_ids": ["{{relId}}"]},
                    {"id": "{{id2}}", "related_id": "{{relId}}"}
                ]
            }
            """);
        Assert.IsNotNull(await BulkBatchOperations.AssociateAsync(dry, "account", assocPayload, null, CancellationToken.None));
        Assert.IsNotNull(await BulkBatchOperations.AssociateAsync(bundle, "account", assocPayload, null, CancellationToken.None));
        Assert.IsNotNull(await BulkBatchOperations.DisassociateAsync(dry, "account", assocPayload, null, CancellationToken.None));
        Assert.IsNotNull(await BulkBatchOperations.DisassociateAsync(bundle, "account", assocPayload, null, CancellationToken.None));
    }

    [TestMethod]
    public async Task BulkTransaction_RealExecuteTransaction_CoversAllOpsAndRollbackFault()
    {
        var fake = MakeFake();
        var id1 = Guid.NewGuid().ToString("D");
        var ownerId = Guid.NewGuid().ToString("D");
        var txPayload = P($$"""
            {
                "operations": [
                    {"operation": "create", "entity_name": "account", "data": {"name": "New Co"} },
                    {"operation": "update", "entity_name": "account", "id": "{{id1}}", "data": {"name": "Upd Co"} },
                    {"operation": "set_state", "entity_name": "account", "id": "{{id1}}", "statecode": 1, "statuscode": 2},
                    {"operation": "assign", "entity_name": "account", "id": "{{id1}}", "owner_id": "{{ownerId}}", "owner_type": "systemuser"},
                    {"operation": "delete", "entity_name": "account", "id": "{{id1}}"}
                ]
            }
            """);

        var dry = MakeBundle(fake, dryRun: true);
        var bundle = MakeBundle(fake);

        Assert.IsNotNull(await BulkScheduleAndTransactionOperations.TransactionAsync(dry, txPayload, null, CancellationToken.None));
        Assert.IsNotNull(await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, txPayload, null, CancellationToken.None));

        // Simulate transaction fault (rollback reporting)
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
            if (req is ExecuteTransactionRequest)
            {
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { Message = "Tx rolled back" },
                    new System.ServiceModel.FaultReason("Tx rolled back"));
            }
            return new OrganizationResponse();
        };
        Assert.IsNotNull(await BulkScheduleAndTransactionOperations.TransactionAsync(MakeBundle(fake), txPayload, null, CancellationToken.None));
    }
}
