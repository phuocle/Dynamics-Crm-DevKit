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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Workflow;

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

        var data = result.StructuredContent!.Value;
        Assert.AreEqual("updated_draft", data.GetProperty("status").GetString());
        Assert.IsFalse(data.GetProperty("wasActive").GetBoolean());
        Assert.IsFalse(data.GetProperty("reactivated").GetBoolean());
        Assert.AreEqual("draft", data.GetProperty("currentState").GetString());
    }

    [TestMethod]
    public async Task UpdateDefinition_ActiveBpf_DefaultActivate_AutoDeactivatesUpdatesAndReactivates()
    {
        var bpfId = Guid.NewGuid();
        var calls = new List<string>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            RowVersion = "10",
            ["category"] = new OptionSetValue(4),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(1),
            ["statuscode"] = new OptionSetValue(2)
        };
        fake.OnExecute = req =>
        {
            if (req is SetStateRequest setState)
            {
                calls.Add($"setstate:{setState.State.Value}:{setState.Status.Value}");
                return new SetStateResponse();
            }
            if (req is UpdateRequest)
            {
                calls.Add("update");
                return new UpdateResponse();
            }
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        using var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject { ["xaml"] = SampleBpfXaml });
        var result = await BpfAuthoringOperations.RunAsync(
            conn, "update_definition", bpfId.ToString("D"), null, null, null, payload, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        CollectionAssert.AreEqual(new[] { "setstate:0:1", "update", "setstate:1:2" }, calls);

        var data = result.StructuredContent!.Value;
        Assert.AreEqual("updated_active", data.GetProperty("status").GetString());
        Assert.IsTrue(data.GetProperty("wasActive").GetBoolean());
        Assert.IsTrue(data.GetProperty("reactivated").GetBoolean());
        Assert.AreEqual("active", data.GetProperty("currentState").GetString());
    }

    [TestMethod]
    public async Task UpdateDefinition_ActiveBpf_ActivateFalse_AutoDeactivatesUpdatesAndStaysDraft()
    {
        var bpfId = Guid.NewGuid();
        var calls = new List<string>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["category"] = new OptionSetValue(4),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(1),
            ["statuscode"] = new OptionSetValue(2)
        };
        fake.OnExecute = req =>
        {
            if (req is SetStateRequest setState)
            {
                calls.Add($"setstate:{setState.State.Value}:{setState.Status.Value}");
                return new SetStateResponse();
            }
            if (req is UpdateRequest)
            {
                calls.Add("update");
                return new UpdateResponse();
            }
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        using var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject { ["xaml"] = SampleBpfXaml, ["activate"] = false });
        var result = await BpfAuthoringOperations.RunAsync(
            conn, "update_definition", bpfId.ToString("D"), null, null, null, payload, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        CollectionAssert.AreEqual(new[] { "setstate:0:1", "update" }, calls);

        var data = result.StructuredContent!.Value;
        Assert.AreEqual("updated_draft", data.GetProperty("status").GetString());
        Assert.IsTrue(data.GetProperty("wasActive").GetBoolean());
        Assert.IsFalse(data.GetProperty("reactivated").GetBoolean());
        Assert.AreEqual("draft", data.GetProperty("currentState").GetString());
    }

    [TestMethod]
    public async Task UpdateDefinition_DraftBpf_ActivateTrue_UpdatesAndActivates()
    {
        var bpfId = Guid.NewGuid();
        var calls = new List<string>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["category"] = new OptionSetValue(4),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(1)
        };
        fake.OnExecute = req =>
        {
            if (req is SetStateRequest setState)
            {
                calls.Add($"setstate:{setState.State.Value}:{setState.Status.Value}");
                return new SetStateResponse();
            }
            if (req is UpdateRequest)
            {
                calls.Add("update");
                return new UpdateResponse();
            }
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        using var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject { ["xaml"] = SampleBpfXaml, ["activate"] = true });
        var result = await BpfAuthoringOperations.RunAsync(
            conn, "update_definition", bpfId.ToString("D"), null, null, null, payload, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        CollectionAssert.AreEqual(new[] { "update", "setstate:1:2" }, calls);

        var data = result.StructuredContent!.Value;
        Assert.AreEqual("updated_active", data.GetProperty("status").GetString());
        Assert.IsFalse(data.GetProperty("wasActive").GetBoolean());
        Assert.IsTrue(data.GetProperty("reactivated").GetBoolean());
        Assert.AreEqual("active", data.GetProperty("currentState").GetString());
    }

    [TestMethod]
    public async Task UpdateDefinition_ActiveBpf_FailureAfterAutoDeactivate_RollsBackOrReportsDraftState()
    {
        var bpfId = Guid.NewGuid();
        var setStateCalls = new List<int>();
        var failRollback = false;
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["category"] = new OptionSetValue(4),
            ["ismanaged"] = false,
            ["statecode"] = new OptionSetValue(1),
            ["statuscode"] = new OptionSetValue(2)
        };
        fake.OnExecute = req =>
        {
            if (req is SetStateRequest setState)
            {
                setStateCalls.Add(setState.State.Value);
                if (setState.State.Value == 1 && failRollback)
                    throw new InvalidOperationException("Rollback failed");
                return new SetStateResponse();
            }
            if (req is UpdateRequest)
                throw new InvalidOperationException("Simulated XAML failure");
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        using var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject { ["xaml"] = SampleBpfXaml });

        // 1. Update fails -> auto rollback reactivates BPF back to Active
        var rollbackOk = await BpfAuthoringOperations.RunAsync(
            conn, "update_definition", bpfId.ToString("D"), null, null, null, payload, CancellationToken.None);
        Assert.IsTrue(rollbackOk.IsError == true);
        CollectionAssert.AreEqual(new[] { 0, 1 }, setStateCalls);
        var rollbackOkText = string.Join("\n", rollbackOk.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
        StringAssert.Contains(rollbackOkText, "automatically reactivated back to Active state");

        // 2. Update fails AND rollback fails -> clearly reports Draft state
        failRollback = true;
        var rollbackFailed = await BpfAuthoringOperations.RunAsync(
            conn, "update_definition", bpfId.ToString("D"), null, null, null, payload, CancellationToken.None);
        Assert.IsTrue(rollbackFailed.IsError == true);
        var rollbackFailedText = string.Join("\n", rollbackFailed.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
        StringAssert.Contains(rollbackFailedText, "Draft state");
    }

    [TestMethod]
    public async Task UpdateDefinition_ManagedBpf_ReturnsErrorWithZeroWrites()
    {
        var bpfId = Guid.NewGuid();
        var writes = 0;
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["category"] = new OptionSetValue(4),
            ["ismanaged"] = true,
            ["statecode"] = new OptionSetValue(1)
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
        var bpfId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var privNames = BpfAuthoringOperations.BuildBackingEntityPrivilegeNames("con_salesbpf");
        var privEntities = privNames.Select(n => new Entity("privilege", Guid.NewGuid()) { ["name"] = n }).ToArray();
        var addPrivRequests = new List<AddPrivilegesRoleRequest>();
        var removePrivRequests = new List<RemovePrivilegeRoleRequest>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "workflow" && id == bpfId)
                return new Entity("workflow", bpfId)
                {
                    ["category"] = new OptionSetValue(4),
                    ["uniquename"] = "con_salesbpf",
                    ["name"] = "Sales BPF"
                };
            throw new InvalidOperationException($"Unexpected retrieve: {entityName}");
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "role")
                return new EntityCollection([new Entity("role", roleId) { ["name"] = "Salesperson" }]);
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
        Task<ModelContextProtocol.Protocol.ElicitResult> Approve(ModelContextProtocol.Protocol.ElicitRequestParams p, CancellationToken _)
        {
            var field = p.RequestedSchema?.Properties?.Keys.FirstOrDefault() ?? "confirm";
            return Task.FromResult(new ModelContextProtocol.Protocol.ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, System.Text.Json.JsonElement>
                {
                    [field] = System.Text.Json.JsonSerializer.SerializeToElement(true)
                }
            });
        }

        // Assign all 6 BPF backing-entity privileges
        var assignPayload = McpPayload.From(new JsonObject
        {
            ["backing_entity"] = "con_salesbpf",
            ["role_ids"] = new JsonArray(roleId.ToString("D")),
            ["depth"] = "organization"
        });
        var assignResult = await BpfAuthoringOperations.RunAsync(
            conn, "assign_roles", bpfId.ToString("D"), null, null, null, assignPayload, CancellationToken.None, Approve);

        Assert.IsFalse(assignResult.IsError == true, assignResult.StructuredContent?.GetRawText());
        Assert.HasCount(1, addPrivRequests);
        Assert.AreEqual(roleId, addPrivRequests[0].RoleId);
        Assert.AreEqual(6, addPrivRequests[0].Privileges.Length);
        Assert.IsTrue(addPrivRequests[0].Privileges.All(p => p.Depth == PrivilegeDepth.Global));

        // Revoke all 6 BPF backing-entity privileges
        var revokeResult = await BpfAuthoringOperations.RunAsync(
            conn, "revoke_roles", bpfId.ToString("D"), null, null, null, assignPayload, CancellationToken.None, Approve);

        Assert.IsFalse(revokeResult.IsError == true, revokeResult.StructuredContent?.GetRawText());
        Assert.HasCount(6, removePrivRequests);
        Assert.IsTrue(removePrivRequests.All(r => r.RoleId == roleId));
    }

    [TestMethod]
    public async Task MutateRoles_BlocksUnrelatedEntity_WrongCategory_MissingId_DeclinedConfirm_And_IncompletePrivileges_ZeroWrites()
    {
        var bpfId = Guid.NewGuid();
        var nonBpfId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var writes = 0;

        var fullPrivs = BpfAuthoringOperations.BuildBackingEntityPrivilegeNames("con_salesbpf")
            .Select(n => new Entity("privilege", Guid.NewGuid()) { ["name"] = n }).ToArray();
        var returnIncompletePrivs = false;

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "workflow" && id == bpfId)
                return new Entity("workflow", bpfId)
                {
                    ["category"] = new OptionSetValue(4),
                    ["uniquename"] = "con_salesbpf",
                    ["name"] = "Sales BPF"
                };
            if (entityName == "workflow" && id == nonBpfId)
                return new Entity("workflow", nonBpfId)
                {
                    ["category"] = new OptionSetValue(0),
                    ["uniquename"] = "con_classicwf",
                    ["name"] = "Classic WF"
                };
            throw new InvalidOperationException("Not found");
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "role")
                return new EntityCollection([new Entity("role", roleId) { ["name"] = "Salesperson" }]);
            if (qe.EntityName == "privilege")
                return new EntityCollection(returnIncompletePrivs ? fullPrivs.Take(5).ToArray() : fullPrivs);
            return new EntityCollection();
        };
        fake.OnExecute = _ => { writes++; return new AddPrivilegesRoleResponse(); };

        using var conn = CreateBundle(fake);
        var basePayload = McpPayload.From(new JsonObject
        {
            ["role_ids"] = new JsonArray(roleId.ToString("D")),
            ["depth"] = "organization"
        });

        // 1. Missing BPF id
        var r1 = await BpfAuthoringOperations.RunAsync(conn, "assign_roles", null, null, null, null,
            McpPayload.From(new JsonObject { ["backing_entity"] = "account", ["role_ids"] = new JsonArray(roleId.ToString("D")) }),
            CancellationToken.None);
        Assert.IsTrue(r1.IsError == true);

        // 2. Wrong workflow category
        var r2 = await BpfAuthoringOperations.RunAsync(conn, "assign_roles", nonBpfId.ToString("D"), null, null, null, basePayload, CancellationToken.None);
        Assert.IsTrue(r2.IsError == true);

        // 3. Unrelated backing_entity mismatch
        var r3 = await BpfAuthoringOperations.RunAsync(conn, "assign_roles", bpfId.ToString("D"), null, null, null,
            McpPayload.From(new JsonObject { ["backing_entity"] = "account", ["role_ids"] = new JsonArray(roleId.ToString("D")) }),
            CancellationToken.None);
        Assert.IsTrue(r3.IsError == true);

        // 3b. R2-06: One valid role_id + one missing role_id -> error & zero writes
        var missingRoleId = Guid.NewGuid();
        var r3b = await BpfAuthoringOperations.RunAsync(conn, "assign_roles", bpfId.ToString("D"), null, null, null,
            McpPayload.From(new JsonObject { ["role_ids"] = new JsonArray(roleId.ToString("D"), missingRoleId.ToString("D")) }),
            CancellationToken.None);
        Assert.IsTrue(r3b.IsError == true);
        StringAssert.Contains(r3b.Content[0].ToString(), missingRoleId.ToString("D"));

        // 3c. R2-06: One valid role_name + one missing role_name -> error & zero writes
        var r3c = await BpfAuthoringOperations.RunAsync(conn, "assign_roles", bpfId.ToString("D"), null, null, null,
            McpPayload.From(new JsonObject { ["role_names"] = new JsonArray("Salesperson", "NonExistentRole") }),
            CancellationToken.None);
        Assert.IsTrue(r3c.IsError == true);
        StringAssert.Contains(r3c.Content[0].ToString(), "NonExistentRole");

        // 4. Incomplete privilege set (only 5 of 6 found) — P2-02
        returnIncompletePrivs = true;
        var r4 = await BpfAuthoringOperations.RunAsync(conn, "assign_roles", bpfId.ToString("D"), null, null, null, basePayload, CancellationToken.None);
        Assert.IsTrue(r4.IsError == true);
        StringAssert.Contains(r4.Content[0].ToString(), "Incomplete BPF backing-entity privilege set");
        returnIncompletePrivs = false;

        // 5. Declined confirmation — P0-02
        Task<ModelContextProtocol.Protocol.ElicitResult> Decline(ModelContextProtocol.Protocol.ElicitRequestParams _, CancellationToken __)
            => Task.FromResult(new ModelContextProtocol.Protocol.ElicitResult { Action = "decline" });
        var r5 = await BpfAuthoringOperations.RunAsync(conn, "assign_roles", bpfId.ToString("D"), null, null, null, basePayload, CancellationToken.None, Decline);
        Assert.IsFalse(r5.IsError == true);
        StringAssert.Contains(r5.StructuredContent?.GetRawText() ?? "", "confirmation_declined");

        // 6. DryRun — zero writes
        using var dryConn = CreateBundle(fake, dryRun: true);
        var r6 = await BpfAuthoringOperations.RunAsync(dryConn, "assign_roles", bpfId.ToString("D"), null, null, null, basePayload, CancellationToken.None);
        Assert.IsFalse(r6.IsError == true);
        StringAssert.Contains(r6.StructuredContent?.GetRawText() ?? "", "not_executed");

        Assert.AreEqual(0, writes, "All blocked/invalid/dry-run/declined paths must perform ZERO writes.");
    }

    [TestMethod]
    public async Task CreateDefinition_RejectsMissingOrMismatchedPublisherPrefix_And_ManageLogicDescriptionIncludesAllBpfActions()
    {
        var writes = 0;
        using var fake = new FakeSdkClient();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        using var conn = CreateBundle(fake);

        // P2-03: missing publisher prefix
        var noPrefixPayload = McpPayload.From(new JsonObject
        {
            ["uniquename"] = "salesbpfwithoutprefix",
            ["xaml"] = SampleBpfXaml
        });
        var res = await BpfAuthoringOperations.RunAsync(conn, "create_definition", null, "NoPrefix", "opportunity", null, noPrefixPayload, CancellationToken.None);
        Assert.IsTrue(res.IsError == true);
        Assert.AreEqual(0, writes);

        // P2-01: ManageLogicTool description advertises all 4 new BPF actions
        var invokeMethod = typeof(DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageLogicTool).GetMethod(nameof(DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageLogicTool.InvokeAsync))!;
        var desc = ((System.ComponentModel.DescriptionAttribute)Attribute.GetCustomAttribute(invokeMethod, typeof(System.ComponentModel.DescriptionAttribute))!).Description;
        StringAssert.Contains(desc, "create_definition");
        StringAssert.Contains(desc, "update_definition");
        StringAssert.Contains(desc, "assign_roles");
        StringAssert.Contains(desc, "revoke_roles");
    }
}
