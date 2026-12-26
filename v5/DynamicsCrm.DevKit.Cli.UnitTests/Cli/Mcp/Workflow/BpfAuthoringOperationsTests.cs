#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Workflow;

[TestClass]
public sealed class BpfAuthoringOperationsTests
{
    private const string SampleBpfXaml = "<Activity xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><Sequence DisplayName=\"BPF\" /></Activity>";

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("sandbox", fake.Client, dryRun, null, fake.Client, fake.Client, null!, null!, null!);

    [TestMethod]
    public async Task CreateDefinition_SdkNative_CreatesCategory4WorkflowPreservesGuidAddsToSolutionAndActivates()
    {
        var preservedId = Guid.NewGuid();
        var solId = Guid.NewGuid();
        Entity? createdEntity = null;
        var addedToSolution = new List<AddSolutionComponentRequest>();
        var setStateRequests = new List<SetStateRequest>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "publisher")
                return new Entity("publisher", id) { ["customizationprefix"] = "con", ["uniquename"] = "contoso", ["friendlyname"] = "Contoso" };
            throw new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969, Message = $"{entityName} With Id = {id:D} Does Not Exist" },
                new FaultReason("Does Not Exist"));
        };

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                return new EntityCollection(
                [
                    new Entity("solution", solId)
                    {
                        ["uniquename"] = "ContosoUnmanaged",
                        ["friendlyname"] = "Contoso Unmanaged",
                        ["ismanaged"] = false,
                        ["publisherid"] = new EntityReference("publisher", Guid.NewGuid()),
                        ["pub.customizationprefix"] = new AliasedValue("publisher", "customizationprefix", "con")
                    }
                ]);
            }
            return new EntityCollection();
        };

        fake.OnCreate = entity =>
        {
            createdEntity = entity;
            return entity.Id == Guid.Empty ? Guid.NewGuid() : entity.Id;
        };

        fake.OnExecute = req =>
        {
            if (req is AddSolutionComponentRequest addReq)
            {
                addedToSolution.Add(addReq);
                return new AddSolutionComponentResponse();
            }
            if (req is SetStateRequest setState)
            {
                setStateRequests.Add(setState);
                return new SetStateResponse();
            }
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        using var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject
        {
            ["xaml"] = SampleBpfXaml,
            ["clientdata"] = "{\"steps\":[]}",
            ["uniquename"] = "con_salesbpf",
            ["description"] = "Sales BPF cloned via SDK",
            ["preserve_id"] = preservedId.ToString("D"),
            ["activate"] = true
        });

        var result = await BpfAuthoringOperations.RunAsync(
            conn, "create_definition", null, "Sales BPF", "opportunity", "ContosoUnmanaged", payload, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.IsNotNull(createdEntity);
        Assert.AreEqual(preservedId, createdEntity!.Id);
        Assert.AreEqual(4, createdEntity.GetAttributeValue<OptionSetValue>("category")?.Value);
        Assert.AreEqual(1, createdEntity.GetAttributeValue<OptionSetValue>("type")?.Value);
        Assert.AreEqual(0, createdEntity.GetAttributeValue<OptionSetValue>("businessprocesstype")?.Value);
        Assert.AreEqual("con_salesbpf", createdEntity.GetAttributeValue<string>("uniquename"));
        Assert.AreEqual("opportunity", createdEntity.GetAttributeValue<string>("primaryentity"));

        Assert.HasCount(1, addedToSolution);
        Assert.AreEqual(29, addedToSolution[0].ComponentType);
        Assert.AreEqual(preservedId, addedToSolution[0].ComponentId);

        Assert.HasCount(1, setStateRequests);
        Assert.AreEqual(1, setStateRequests[0].State.Value);
        Assert.AreEqual(2, setStateRequests[0].Status.Value);

        var data = result.StructuredContent!.Value;
        Assert.AreEqual("created_active", data.GetProperty("status").GetString());
        Assert.IsTrue(data.GetProperty("activated").GetBoolean());
        Assert.IsTrue(data.GetProperty("guidPreserved").GetBoolean());
    }

    [TestMethod]
    public async Task UpdateDefinition_DraftBpf_UpdatesXamlClientDataWithConcurrencyCheck()
    {
        var bpfId = Guid.NewGuid();
        UpdateRequest? capturedUpdate = null;

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            RowVersion = "42",
            ["name"] = "Old BPF",
            ["uniquename"] = "con_salesbpf",
            ["category"] = new OptionSetValue(4),
            ["type"] = new OptionSetValue(1),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(1)
        };
        fake.OnExecute = req =>
        {
            if (req is UpdateRequest upd)
            {
                capturedUpdate = upd;
                return new UpdateResponse();
            }
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        using var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject
        {
            ["xaml"] = SampleBpfXaml,
            ["clientdata"] = "{\"updated\":true}",
            ["expected_version"] = "42"
        });

        var result = await BpfAuthoringOperations.RunAsync(
            conn, "update_definition", bpfId.ToString("D"), "Updated BPF", null, null, payload, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.IsNotNull(capturedUpdate);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, capturedUpdate!.ConcurrencyBehavior);
        Assert.AreEqual("42", capturedUpdate.Target.RowVersion);
        Assert.AreEqual("Updated BPF", capturedUpdate.Target.GetAttributeValue<string>("name"));
        Assert.AreEqual("{\"updated\":true}", capturedUpdate.Target.GetAttributeValue<string>("clientdata"));
    }

    [TestMethod]
    public async Task UpdateDefinition_ActiveOrManagedBpf_ReturnsErrorWithZeroWrites()
    {
        var bpfId = Guid.NewGuid();
        var writes = 0;
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["category"] = new OptionSetValue(4),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(1) // Active!
        };
        fake.OnExecute = _ => { writes++; return new UpdateResponse(); };

        using var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject { ["xaml"] = SampleBpfXaml });
        var result = await BpfAuthoringOperations.RunAsync(
            conn, "update_definition", bpfId.ToString("D"), null, null, null, payload, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task AssignRoles_And_RevokeRoles_GrantsAndRevokesSixBackingEntityPrivileges()
    {
        var roleId = Guid.NewGuid();
        var privNames = BpfAuthoringOperations.BuildBackingEntityPrivilegeNames("con_salesbpf");
        var privEntities = privNames.Select(n => new Entity("privilege", Guid.NewGuid()) { ["name"] = n }).ToArray();
        var addPrivRequests = new List<AddPrivilegesRoleRequest>();
        var removePrivRequests = new List<RemovePrivilegeRoleRequest>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "privilege")
                return new EntityCollection(privEntities);
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is AddPrivilegesRoleRequest add)
            {
                addPrivRequests.Add(add);
                return new AddPrivilegesRoleResponse();
            }
            if (req is RemovePrivilegeRoleRequest rem)
            {
                removePrivRequests.Add(rem);
                return new RemovePrivilegeRoleResponse();
            }
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        using var conn = CreateBundle(fake);

        // Assign all 6 BPF backing-entity privileges
        var assignPayload = McpPayload.From(new JsonObject
        {
            ["backing_entity"] = "con_salesbpf",
            ["role_ids"] = new JsonArray(roleId.ToString("D")),
            ["depth"] = "organization"
        });
        var assignResult = await BpfAuthoringOperations.RunAsync(
            conn, "assign_roles", null, null, null, null, assignPayload, CancellationToken.None);

        Assert.IsFalse(assignResult.IsError == true, assignResult.StructuredContent?.GetRawText());
        Assert.HasCount(1, addPrivRequests);
        Assert.AreEqual(roleId, addPrivRequests[0].RoleId);
        Assert.AreEqual(6, addPrivRequests[0].Privileges.Length);
        Assert.IsTrue(addPrivRequests[0].Privileges.All(p => p.Depth == PrivilegeDepth.Global));

        // Revoke all 6 BPF backing-entity privileges
        var revokeResult = await BpfAuthoringOperations.RunAsync(
            conn, "revoke_roles", null, null, null, null, assignPayload, CancellationToken.None);

        Assert.IsFalse(revokeResult.IsError == true, revokeResult.StructuredContent?.GetRawText());
        Assert.HasCount(6, removePrivRequests);
        Assert.IsTrue(removePrivRequests.All(r => r.RoleId == roleId));
    }
}
