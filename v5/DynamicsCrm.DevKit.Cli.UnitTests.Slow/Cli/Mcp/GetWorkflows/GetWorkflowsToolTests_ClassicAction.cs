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
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetWorkflows;

[TestClass]
public sealed class GetWorkflowsToolTests_ClassicAction
{
    private const string NewApproveSampleXaml = """
        <Activity x:Class="XrmWorkflow00000000000000000000000000000001"
                  xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                  xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk"
                  xmlns:mxsw="clr-namespace:Microsoft.Xrm.Sdk.Workflow;assembly=Microsoft.Xrm.Sdk.Workflow"
                  xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <x:Members>
            <x:Property Name="InputEntities" Type="InArgument(scg:IDictionary(x:String, mxs:Entity))" />
            <x:Property Name="CreatedEntities" Type="InArgument(scg:IDictionary(x:String, mxs:Entity))" />
            <x:Property Name="Target" Type="InArgument(mxs:EntityReference)">
              <x:Property.Attributes>
                <mxsw:ArgumentRequiredAttribute Value="True" />
                <mxsw:ArgumentTargetAttribute Value="True" />
                <mxsw:ArgumentEntityAttribute Value="account" />
              </x:Property.Attributes>
            </x:Property>
            <x:Property Name="Reason" Type="InArgument(x:String)">
              <x:Property.Attributes>
                <mxsw:ArgumentRequiredAttribute Value="True" />
                <mxsw:ArgumentTargetAttribute Value="False" />
                <mxsw:ArgumentDescriptionAttribute Value="Approval reason" />
              </x:Property.Attributes>
            </x:Property>
            <x:Property Name="Accepted" Type="OutArgument(x:Boolean)">
              <x:Property.Attributes>
                <mxsw:ArgumentRequiredAttribute Value="False" />
                <mxsw:ArgumentTargetAttribute Value="False" />
                <mxsw:ArgumentDescriptionAttribute Value="Whether approved" />
              </x:Property.Attributes>
            </x:Property>
          </x:Members>
        </Activity>
        """;

    // ──────────────────────────────────────────────────────────────────
    // L393.1 — Simulated example: new_Approve on account (Reason:string -> Accepted:boolean, Draft)
    // ──────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Detail_NewApprove_BoundToAccount_ReadsSignatureFromSampleXaml()
    {
        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            DisplayName = "Approve Account",
            PrimaryEntity = "account",
            State = 0,
            Status = 1,
            Xaml = NewApproveSampleXaml
        };

        var result = await harness.RunAsync("detail", id: harness.Id.ToString("D"));
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());

        var root = result.StructuredContent!.Value;
        Assert.AreEqual("classic_action", root.GetProperty("resource").GetString());
        Assert.AreEqual("detail", root.GetProperty("action").GetString());
        Assert.AreEqual(harness.Id, root.GetProperty("workflowId").GetGuid());
        Assert.AreEqual("new_Approve", root.GetProperty("uniqueName").GetString());
        Assert.AreEqual("account", root.GetProperty("primaryEntity").GetString());
        Assert.AreEqual("bound", root.GetProperty("binding").GetString());
        Assert.AreEqual("draft", root.GetProperty("state").GetString());
        Assert.AreEqual("complete", root.GetProperty("xamlParseStatus").GetString());
        Assert.AreEqual("account", root.GetProperty("targetEntity").GetString());
        Assert.IsFalse(root.GetProperty("xamlAuthoringSupported").GetBoolean());

        var inputs = root.GetProperty("inputParameters");
        Assert.AreEqual(1, inputs.GetArrayLength());
        Assert.AreEqual("Reason", inputs[0].GetProperty("Name").GetString());
        Assert.AreEqual("string", inputs[0].GetProperty("Type").GetString());
        Assert.IsTrue(inputs[0].GetProperty("Required").GetBoolean());

        var outputs = root.GetProperty("outputParameters");
        Assert.AreEqual(1, outputs.GetArrayLength());
        Assert.AreEqual("Accepted", outputs[0].GetProperty("Name").GetString());
        Assert.AreEqual("boolean", outputs[0].GetProperty("Type").GetString());
    }

    [TestMethod]
    public async Task Create_NewApprove_BlockedByUnsupportedXamlAuthoring_ZeroWrites_NoCustomApiRedirect()
    {
        using var harness = new ClassicActionHarness();

        var payload = new JsonObject
        {
            ["unique_name"] = "new_Approve",
            ["binding"] = "bound",
            ["input_parameters"] = new JsonArray
            {
                new JsonObject { ["name"] = "Reason", ["type"] = "string", ["required"] = true }
            },
            ["output_parameters"] = new JsonArray
            {
                new JsonObject { ["name"] = "Accepted", ["type"] = "boolean" }
            },
            ["xaml"] = NewApproveSampleXaml
        };

        var result = await harness.RunAsync("create", name: "new_Approve", entityName: "account", payload: payload);
        Assert.IsTrue(result.IsError == true);

        var details = UnwrapDetails(result);
        Assert.AreEqual("unsupported_xaml_authoring", details.GetProperty("status").GetString());
        Assert.AreEqual("unsupported_xaml_authoring", details.GetProperty("code").GetString());
        Assert.IsFalse(details.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, details.GetProperty("writesPerformed").GetInt32());
        Assert.IsFalse(details.GetProperty("redirectedToCustomApi").GetBoolean());

        Assert.AreEqual(0, harness.CreateCount);
        Assert.AreEqual(0, harness.UpdateCount);
        Assert.AreEqual(0, harness.ExecuteUpdateRequests.Count);
        Assert.AreEqual(0, harness.DeletedTargets.Count);
    }

    // ──────────────────────────────────────────────────────────────────
    // L393.1 — List, Detail category guard, ActivityReference fallback
    // ──────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task List_FiltersCategory3Type1_AndMapsGlobalAndBoundItems()
    {
        using var harness = new ClassicActionHarness();
        var boundId = Guid.NewGuid();
        var globalId = Guid.NewGuid();
        QueryExpression? capturedQuery = null;

        harness.OnListQuery = q =>
        {
            capturedQuery = q;
            return new EntityCollection(
            [
                new Entity("workflow", boundId)
                {
                    ["uniquename"] = "new_Approve",
                    ["name"] = "Approve Account",
                    ["primaryentity"] = "account",
                    ["category"] = new OptionSetValue(3),
                    ["type"] = new OptionSetValue(1),
                    ["statecode"] = new OptionSetValue(0),
                    ["statuscode"] = new OptionSetValue(1),
                    ["ismanaged"] = false,
                    ["versionnumber"] = 100L
                },
                new Entity("workflow", globalId)
                {
                    ["uniquename"] = "new_GlobalPing",
                    ["name"] = "Global Ping",
                    ["primaryentity"] = "none",
                    ["category"] = new OptionSetValue(3),
                    ["type"] = new OptionSetValue(1),
                    ["statecode"] = new OptionSetValue(1),
                    ["statuscode"] = new OptionSetValue(2),
                    ["ismanaged"] = true,
                    ["versionnumber"] = 200L
                }
            ]);
        };

        var result = await harness.RunAsync("list", entityName: "global", payload: new JsonObject { ["status"] = "active", ["max_records"] = 25 });
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.IsNotNull(capturedQuery);

        var conditions = capturedQuery!.Criteria.Conditions;
        Assert.IsTrue(conditions.Any(c => c.AttributeName == "type" && Equals(c.Values[0], 1)));
        Assert.IsTrue(conditions.Any(c => c.AttributeName == "category" && Equals(c.Values[0], 3)));
        Assert.IsTrue(conditions.Any(c => c.AttributeName == "primaryentity" && Equals(c.Values[0], "none")));
        Assert.IsTrue(conditions.Any(c => c.AttributeName == "statecode" && Equals(c.Values[0], 1)));
        Assert.AreEqual(25, capturedQuery.TopCount);

        var items = result.StructuredContent!.Value.GetProperty("items");
        Assert.AreEqual(2, items.GetArrayLength());
        Assert.AreEqual("bound", items[0].GetProperty("binding").GetString());
        Assert.AreEqual("global", items[1].GetProperty("binding").GetString());
        Assert.AreEqual("active", items[1].GetProperty("state").GetString());
    }

    [TestMethod]
    public async Task Detail_RejectsNonCategory3Workflow()
    {
        using var harness = new ClassicActionHarness { Category = 0 };
        var result = await harness.RunAsync("detail", id: harness.Id.ToString("D"));
        Assert.IsTrue(result.IsError == true);
        var details = UnwrapDetails(result);
        Assert.AreEqual("invalid_category", details.GetProperty("status").GetString());
        Assert.AreEqual(0, details.GetProperty("category").GetInt32());
    }

    [TestMethod]
    public async Task Detail_ActivityReferenceFallback_ExtractsSignature()
    {
        const string fallbackXaml = """
            <Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                      xmlns:mxsw="clr-namespace:Microsoft.Xrm.Sdk.Workflow;assembly=Microsoft.Xrm.Sdk.Workflow">
              <mxsw:ActivityReference Name="Note" ArgumentDirection="Input" ArgumentType="System.String" Required="True" />
              <mxsw:ActivityReference Name="Score" ArgumentDirection="Output" ArgumentType="System.Int32" />
            </Activity>
            """;

        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_ScoreLead",
            PrimaryEntity = "none",
            Xaml = fallbackXaml
        };

        var result = await harness.RunAsync("detail", id: harness.Id.ToString("D"));
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("global", root.GetProperty("binding").GetString());
        Assert.AreEqual("Note", root.GetProperty("inputParameters")[0].GetProperty("Name").GetString());
        Assert.AreEqual("string", root.GetProperty("inputParameters")[0].GetProperty("Type").GetString());
        Assert.AreEqual("Score", root.GetProperty("outputParameters")[0].GetProperty("Name").GetString());
        Assert.AreEqual("integer", root.GetProperty("outputParameters")[0].GetProperty("Type").GetString());
    }

    // ──────────────────────────────────────────────────────────────────
    // L393.1 — Validate & Update guards (duplicate, binding, types, Active, Draft)
    // ──────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Validate_ValidBoundAction_PassesWithAuthoringGuidance_ZeroWrites()
    {
        using var harness = new ClassicActionHarness();
        var payload = new JsonObject
        {
            ["unique_name"] = "new_Approve",
            ["binding"] = "bound",
            ["input_parameters"] = new JsonArray
            {
                new JsonObject { ["name"] = "Reason", ["type"] = "string", ["required"] = true }
            },
            ["output_parameters"] = new JsonArray
            {
                new JsonObject { ["name"] = "Accepted", ["type"] = "boolean" }
            }
        };

        var result = await harness.RunAsync("validate", entityName: "account", payload: payload);
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());

        var root = result.StructuredContent!.Value;
        Assert.IsTrue(root.GetProperty("valid").GetBoolean());
        Assert.AreEqual("new_Approve", root.GetProperty("uniqueName").GetString());
        Assert.AreEqual("bound", root.GetProperty("binding").GetString());
        Assert.AreEqual("account", root.GetProperty("primaryEntity").GetString());
        Assert.IsFalse(root.GetProperty("xamlAuthoringSupported").GetBoolean());
        Assert.AreEqual("unsupported_xaml_authoring", root.GetProperty("authoringBlockedReason").GetString());
        Assert.AreEqual(0, harness.CreateCount);
        Assert.AreEqual(0, harness.ExecuteUpdateRequests.Count);
    }

    [TestMethod]
    public async Task Validate_DuplicateUniqueName_ReturnsError_ZeroWrites()
    {
        using var harness = new ClassicActionHarness();
        harness.ExistingUniqueNameConflict = new Entity("workflow", Guid.NewGuid())
        {
            ["uniquename"] = "new_Approve",
            ["name"] = "Existing Approve",
            ["category"] = new OptionSetValue(3),
            ["statecode"] = new OptionSetValue(1)
        };

        var payload = new JsonObject
        {
            ["unique_name"] = "new_Approve",
            ["binding"] = "bound"
        };

        var result = await harness.RunAsync("validate", entityName: "account", payload: payload);
        Assert.IsTrue(result.IsError == true);
        var details = UnwrapDetails(result);
        Assert.IsFalse(details.GetProperty("valid").GetBoolean());
        Assert.IsTrue(HasErrorCode(details, "duplicate_unique_name"));
        Assert.AreEqual(0, harness.CreateCount);
    }

    [TestMethod]
    [DataRow("global", "account")]
    [DataRow("bound", "none")]
    [DataRow("bound", "")]
    [DataRow("custom_invalid", "account")]
    public async Task Validate_InvalidBinding_ReturnsError_ZeroWrites(string binding, string entityName)
    {
        using var harness = new ClassicActionHarness();
        var payload = new JsonObject
        {
            ["unique_name"] = "new_TestAction",
            ["binding"] = binding
        };

        var result = await harness.RunAsync("validate", entityName: entityName, payload: payload);
        Assert.IsTrue(result.IsError == true);
        var details = UnwrapDetails(result);
        Assert.IsFalse(details.GetProperty("valid").GetBoolean());
        Assert.IsTrue(HasErrorCode(details, "invalid_binding"));
        Assert.AreEqual(0, harness.CreateCount);
    }

    [TestMethod]
    public async Task Validate_InvalidParameterType_ReturnsError()
    {
        using var harness = new ClassicActionHarness();
        var payload = new JsonObject
        {
            ["unique_name"] = "new_TestAction",
            ["binding"] = "global",
            ["input_parameters"] = new JsonArray
            {
                new JsonObject { ["name"] = "BadArg", ["type"] = "guid_blob" }
            }
        };

        var result = await harness.RunAsync("validate", payload: payload);
        Assert.IsTrue(result.IsError == true);
        var details = UnwrapDetails(result);
        Assert.IsTrue(HasErrorCode(details, "invalid_parameter_type"));
    }

    [TestMethod]
    public async Task Update_WhenActive_BlockedWithActiveProcessBlocked_ZeroWrites()
    {
        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            PrimaryEntity = "account",
            State = 1,
            Status = 2
        };

        var result = await harness.RunAsync("update", id: harness.Id.ToString("D"), entityName: "account",
            payload: new JsonObject { ["xaml"] = NewApproveSampleXaml });

        Assert.IsTrue(result.IsError == true);
        var details = UnwrapDetails(result);
        Assert.AreEqual("active_process_blocked", details.GetProperty("status").GetString());
        Assert.AreEqual("active_process_blocked", details.GetProperty("code").GetString());
        Assert.AreEqual("active", details.GetProperty("currentState").GetString());
        Assert.IsFalse(details.GetProperty("redirectedToCustomApi").GetBoolean());
        Assert.AreEqual(0, harness.ExecuteUpdateRequests.Count);
        Assert.AreEqual(0, harness.UpdateCount);
    }

    [TestMethod]
    public async Task Update_WhenDraft_BlockedWithUnsupportedXamlAuthoring_ZeroWrites()
    {
        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            PrimaryEntity = "account",
            State = 0,
            Status = 1
        };

        var result = await harness.RunAsync("update", id: harness.Id.ToString("D"), entityName: "account",
            payload: new JsonObject { ["xaml"] = NewApproveSampleXaml });

        Assert.IsTrue(result.IsError == true);
        var details = UnwrapDetails(result);
        Assert.AreEqual("unsupported_xaml_authoring", details.GetProperty("status").GetString());
        Assert.AreEqual("unsupported_xaml_authoring", details.GetProperty("code").GetString());
        Assert.IsFalse(details.GetProperty("redirectedToCustomApi").GetBoolean());
        Assert.AreEqual(0, harness.ExecuteUpdateRequests.Count);
        Assert.AreEqual(0, harness.UpdateCount);
    }

    // ──────────────────────────────────────────────────────────────────
    // L393.2 — Activate & Deactivate (state transition, concurrency, readback, dry-run)
    // ──────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task ActivateAndDeactivate_Category3_UpdatesWithConcurrencyAndReadsBackState()
    {
        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            PrimaryEntity = "account",
            State = 0,
            Status = 1,
            VersionNumber = 50
        };

        var activated = await harness.RunAsync("activate", id: harness.Id.ToString("D"));
        Assert.IsFalse(activated.IsError == true, activated.StructuredContent?.GetRawText());
        var actRoot = activated.StructuredContent!.Value;
        Assert.AreEqual("updated", actRoot.GetProperty("status").GetString());
        Assert.AreEqual("draft", actRoot.GetProperty("previousState").GetString());
        Assert.AreEqual("active", actRoot.GetProperty("currentState").GetString());
        Assert.AreEqual(2, actRoot.GetProperty("currentStatusCode").GetInt32());

        var deactivated = await harness.RunAsync("deactivate", id: harness.Id.ToString("D"));
        Assert.IsFalse(deactivated.IsError == true, deactivated.StructuredContent?.GetRawText());
        var deactRoot = deactivated.StructuredContent!.Value;
        Assert.AreEqual("updated", deactRoot.GetProperty("status").GetString());
        Assert.AreEqual("active", deactRoot.GetProperty("previousState").GetString());
        Assert.AreEqual("draft", deactRoot.GetProperty("currentState").GetString());
        Assert.AreEqual(1, deactRoot.GetProperty("currentStatusCode").GetInt32());

        Assert.AreEqual(2, harness.ExecuteUpdateRequests.Count);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, harness.ExecuteUpdateRequests[0].ConcurrencyBehavior);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, harness.ExecuteUpdateRequests[1].ConcurrencyBehavior);
    }

    [TestMethod]
    public async Task Activate_DryRun_PerformsZeroWrites()
    {
        using var harness = new ClassicActionHarness(dryRun: true)
        {
            UniqueName = "new_Approve",
            State = 0,
            Status = 1
        };

        var result = await harness.RunAsync("activate", id: harness.Id.ToString("D"));
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("not_executed", root.GetProperty("status").GetString());
        Assert.AreEqual("active", root.GetProperty("requestedState").GetString());
        Assert.AreEqual(0, harness.ExecuteUpdateRequests.Count);
    }

    [TestMethod]
    public async Task Activate_RejectsWrongCategory_ZeroWrites()
    {
        using var harness = new ClassicActionHarness { Category = 0, State = 0, Status = 1 };
        var result = await harness.RunAsync("activate", id: harness.Id.ToString("D"));
        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("invalid_category", UnwrapDetails(result).GetProperty("status").GetString());
        Assert.AreEqual(0, harness.ExecuteUpdateRequests.Count);
    }

    // ──────────────────────────────────────────────────────────────────
    // L393.2 — Delete (Draft, unmanaged, steps, layers, dependencies, confirmation, dry-run, keep assembly)
    // ──────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Delete_WhenActive_BlockedNotDraft_ZeroDeletes()
    {
        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            State = 1,
            Status = 2,
            IsManaged = false
        };

        var result = await harness.RunAsync("delete", id: harness.Id.ToString("D"));
        Assert.IsTrue(result.IsError == true);
        var details = UnwrapDetails(result);
        Assert.AreEqual("blocked_not_draft", details.GetProperty("status").GetString());
        Assert.IsTrue(details.GetProperty("sharedAssembliesPreserved").GetBoolean());
        Assert.AreEqual(0, harness.DeletedTargets.Count);
    }

    [TestMethod]
    public async Task Delete_WhenManaged_BlockedManaged_ZeroDeletes()
    {
        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            State = 0,
            Status = 1,
            IsManaged = true
        };

        var result = await harness.RunAsync("delete", id: harness.Id.ToString("D"));
        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("blocked_managed", UnwrapDetails(result).GetProperty("status").GetString());
        Assert.AreEqual(0, harness.DeletedTargets.Count);
    }

    [TestMethod]
    public async Task Delete_WhenSdkStepsAndDependenciesExist_ReturnsBlockedIdsAndPreservesSharedAssembly()
    {
        var stepId = Guid.NewGuid();
        var pluginTypeId = Guid.NewGuid();
        var dependentObjectId = Guid.NewGuid();

        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            State = 0,
            Status = 1,
            IsManaged = false
        };
        harness.AttachedSteps.Add(new Entity("sdkmessageprocessingstep", stepId)
        {
            ["name"] = "Contoso.Plugins.ApprovePlugin: new_Approve of account",
            ["statecode"] = new OptionSetValue(0),
            ["stage"] = new OptionSetValue(40),
            ["mode"] = new OptionSetValue(0),
            ["plugintypeid"] = new EntityReference("plugintype", pluginTypeId)
        });
        harness.DeleteDependencies.Add(new Entity("dependency")
        {
            ["dependentcomponentobjectid"] = dependentObjectId,
            ["dependentcomponenttype"] = new OptionSetValue(29),
            ["requiredcomponentobjectid"] = harness.Id,
            ["requiredcomponenttype"] = new OptionSetValue(29)
        });

        var result = await harness.RunAsync("delete", id: harness.Id.ToString("D"));
        Assert.IsTrue(result.IsError == true);

        var details = UnwrapDetails(result);
        Assert.AreEqual("blocked_dependencies", details.GetProperty("status").GetString());
        Assert.IsTrue(details.GetProperty("sharedAssembliesPreserved").GetBoolean());

        var blockedIds = details.GetProperty("blockedIds").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.Contains(blockedIds, stepId.ToString("D"));
        CollectionAssert.Contains(blockedIds, dependentObjectId.ToString("D"));
        Assert.AreEqual(1, details.GetProperty("blockingSteps").GetArrayLength());
        Assert.AreEqual(0, harness.DeletedTargets.Count);
    }

    [TestMethod]
    public async Task Delete_WhenBlockingSolutionLayerExists_Blocked_ZeroDeletes()
    {
        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            State = 0,
            Status = 1,
            IsManaged = false
        };
        harness.SolutionLayers.Add(new Entity("msdyn_componentlayer")
        {
            ["msdyn_order"] = 1,
            ["msdyn_solutionname"] = "ContosoManaged"
        });

        var result = await harness.RunAsync("delete", id: harness.Id.ToString("D"));
        Assert.IsTrue(result.IsError == true);
        var details = UnwrapDetails(result);
        Assert.AreEqual("blocked_dependencies", details.GetProperty("status").GetString());
        Assert.AreEqual("ContosoManaged", details.GetProperty("blockingSolutionLayers")[0].GetProperty("solutionName").GetString());
        Assert.AreEqual(0, harness.DeletedTargets.Count);
    }

    [TestMethod]
    public async Task Delete_DryRun_ZeroDeletes()
    {
        using var harness = new ClassicActionHarness(dryRun: true)
        {
            UniqueName = "new_Approve",
            State = 0,
            Status = 1,
            IsManaged = false
        };

        var result = await harness.RunAsync("delete", id: harness.Id.ToString("D"));
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("not_executed", root.GetProperty("status").GetString());
        Assert.IsTrue(root.GetProperty("sharedAssembliesPreserved").GetBoolean());
        Assert.AreEqual(0, harness.DeletedTargets.Count);
    }

    [TestMethod]
    public async Task Delete_ConfirmationDeclined_ZeroDeletes()
    {
        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            State = 0,
            Status = 1,
            IsManaged = false
        };

        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> declineUser = (_, _) =>
            Task.FromResult(new ElicitResult { Action = "decline" });

        var result = await harness.RunAsync("delete", id: harness.Id.ToString("D"), askUser: declineUser);
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("confirmation_declined", root.GetProperty("status").GetString());
        Assert.AreEqual(0, harness.DeletedTargets.Count);
    }

    [TestMethod]
    public async Task Delete_Confirmed_DeletesOnlyWorkflowAndPreservesSharedAssembly()
    {
        using var harness = new ClassicActionHarness
        {
            UniqueName = "new_Approve",
            DisplayName = "Approve Account",
            PrimaryEntity = "account",
            State = 0,
            Status = 1,
            IsManaged = false,
            Xaml = NewApproveSampleXaml
        };

        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> acceptUser = (_, _) =>
            Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmDeleteClassicAction"] = JsonSerializer.SerializeToElement(true)
                }
            });

        var result = await harness.RunAsync("delete", id: harness.Id.ToString("D"), askUser: acceptUser);
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());

        var root = result.StructuredContent!.Value;
        Assert.AreEqual("deleted", root.GetProperty("status").GetString());
        Assert.IsTrue(root.GetProperty("sharedAssembliesPreserved").GetBoolean());
        var backupPath = root.GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
        Assert.IsTrue(File.Exists(backupPath!));

        Assert.AreEqual(1, harness.DeletedTargets.Count);
        Assert.AreEqual(("workflow", harness.Id), harness.DeletedTargets[0]);
        Assert.IsFalse(harness.DeletedTargets.Any(t => string.Equals(t.Entity, "pluginassembly", StringComparison.OrdinalIgnoreCase)));
    }

    // ──────────────────────────────────────────────────────────────────
    // Helpers & Harness
    // ──────────────────────────────────────────────────────────────────

    private static JsonElement UnwrapDetails(CallToolResult result)
    {
        var root = result.StructuredContent!.Value;
        return root.TryGetProperty("details", out var wrapped) ? wrapped : root;
    }

    private static bool HasErrorCode(JsonElement details, string code) =>
        details.GetProperty("errors").EnumerateArray()
            .Any(e => string.Equals(e.GetProperty("code").GetString(), code, StringComparison.Ordinal));

    private sealed class ClassicActionHarness : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly ConnectionBundle _conn;
        private readonly string _tempWorkspace;

        internal Guid Id { get; } = Guid.NewGuid();
        internal Guid SdkMessageId { get; } = Guid.NewGuid();
        internal string UniqueName { get; init; } = "new_Approve";
        internal string DisplayName { get; init; } = "Approve Account";
        internal string PrimaryEntity { get; init; } = "account";
        internal int Category { get; init; } = 3;
        internal int Type { get; init; } = 1;
        internal int State { get; set; }
        internal int Status { get; set; } = 1;
        internal bool IsManaged { get; init; }
        internal long VersionNumber { get; set; } = 72;
        internal string? Xaml { get; init; }

        internal Entity? ExistingUniqueNameConflict { get; set; }
        internal List<Entity> AttachedSteps { get; } = [];
        internal List<Entity> SolutionLayers { get; } = [];
        internal List<Entity> DeleteDependencies { get; } = [];
        internal Func<QueryExpression, EntityCollection>? OnListQuery { get; set; }

        internal int CreateCount { get; private set; }
        internal int UpdateCount { get; private set; }
        internal List<UpdateRequest> ExecuteUpdateRequests { get; } = [];
        internal List<(string Entity, Guid Id)> DeletedTargets { get; } = [];

        internal ClassicActionHarness(bool dryRun = false)
        {
            _tempWorkspace = Path.Combine(Path.GetTempPath(), "devkit-classic-action-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempWorkspace);

            _conn = new ConnectionBundle("sandbox", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
                null!, null!, null!);

            _fake.OnRetrieve = (table, id, _) =>
            {
                Assert.AreEqual("workflow", table);
                Assert.AreEqual(Id, id);
                var row = new Entity("workflow", id)
                {
                    RowVersion = VersionNumber.ToString(),
                    ["uniquename"] = UniqueName,
                    ["name"] = DisplayName,
                    ["primaryentity"] = PrimaryEntity,
                    ["category"] = new OptionSetValue(Category),
                    ["type"] = new OptionSetValue(Type),
                    ["statecode"] = new OptionSetValue(State),
                    ["statuscode"] = new OptionSetValue(Status),
                    ["ismanaged"] = IsManaged,
                    ["versionnumber"] = VersionNumber,
                    ["sdkmessageid"] = new EntityReference("sdkmessage", SdkMessageId)
                };
                if (Xaml != null)
                    row["xaml"] = Xaml;
                return row;
            };

            _fake.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe)
                {
                    if (qe.EntityName == "sdkmessageprocessingstep")
                        return new EntityCollection(AttachedSteps);
                    if (qe.EntityName == "msdyn_componentlayer")
                        return new EntityCollection(SolutionLayers);
                    if (qe.EntityName == "workflow")
                    {
                        if (OnListQuery != null)
                            return OnListQuery(qe);
                        if (ExistingUniqueNameConflict != null)
                            return new EntityCollection([ExistingUniqueNameConflict]);
                        return new EntityCollection();
                    }
                }
                return new EntityCollection();
            };

            _fake.OnExecute = request =>
            {
                if (request is UpdateRequest update)
                {
                    ExecuteUpdateRequests.Add(update);
                    State = update.Target.GetAttributeValue<OptionSetValue>("statecode").Value;
                    Status = update.Target.GetAttributeValue<OptionSetValue>("statuscode").Value;
                    VersionNumber++;
                    return new UpdateResponse();
                }
                if (request is RetrieveDependenciesForDeleteRequest)
                {
                    return new RetrieveDependenciesForDeleteResponse
                    {
                        Results = { ["EntityCollection"] = new EntityCollection(DeleteDependencies) }
                    };
                }
                throw new InvalidOperationException($"Unexpected Execute request: {request.GetType().Name}");
            };

            _fake.OnCreate = _ =>
            {
                CreateCount++;
                return Guid.NewGuid();
            };

            _fake.OnUpdate = _ => UpdateCount++;

            _fake.OnDelete = (entity, id) => DeletedTargets.Add((entity, id));
        }

        internal Task<CallToolResult> RunAsync(
            string action,
            string? id = null,
            string? name = null,
            string? entityName = null,
            string? solutionName = null,
            JsonObject? payload = null,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null) =>
            ClassicActionOperations.RunAsync(
                _conn,
                action,
                id,
                name,
                entityName,
                solutionName,
                McpPayload.From(payload),
                askUser,
                () => Task.FromResult<string?>(_tempWorkspace),
                CancellationToken.None);

        public void Dispose()
        {
            _fake.Dispose();
            try
            {
                if (Directory.Exists(_tempWorkspace))
                    Directory.Delete(_tempWorkspace, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }
}
