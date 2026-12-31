#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageChoice;

/// <summary>
/// DEVKIT-CHOICES-001 (Step 7A) unit tests covering:
/// - L225.2 / L247.1: update_state_labels via UpdateStateValueRequest
/// - L226.5 / L247.2: update_external_values via Web API POST UpdateOptionValue
/// - L246.1: reorder via OrderOptionRequest (strictly blocking statuscode / statecode)
/// - L247.3: update_option_descriptions per-option Description on Global Choice
/// - L247.4: update_options by integer value (duplicate labels) + legacy OldLabel:NewLabel ambiguity check
/// - Dry-run zero-write guarantees across all operations
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ManageChoiceToolTests_Step7A
{
    private int _previousWaitScalePercent;

    [TestInitialize]
    public void Setup()
    {
        _previousWaitScalePercent = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
    }

    [TestCleanup]
    public void Cleanup()
    {
        MetadataOperationWaitHelper.WaitScalePercent = _previousWaitScalePercent;
    }

    // -------------------------------------------------------------------------
    // Test Harness Helpers
    // -------------------------------------------------------------------------

    private sealed class CapturedWebApiCall
    {
        public HttpMethod Method { get; init; } = HttpMethod.Post;
        public string QueryString { get; init; } = "";
        public string? Body { get; init; }
        public string? ContentType { get; init; }
    }

    private sealed class FakeWebApi : IWebApiExecutor
    {
        public List<CapturedWebApiCall> Calls { get; } = [];
        public Func<CapturedWebApiCall, HttpResponseMessage>? Handler { get; set; }
        public string CurrentAccessToken => "fake-token";

        public HttpResponseMessage ExecuteWebRequest(
            HttpMethod method,
            string queryString,
            string body,
            Dictionary<string, List<string>> customHeaders,
            string? contentType = null,
            CancellationToken cancellationToken = default)
        {
            var call = new CapturedWebApiCall
            {
                Method = method,
                QueryString = queryString,
                Body = body,
                ContentType = contentType
            };
            Calls.Add(call);
            return Handler != null
                ? Handler(call)
                : new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        public Task<HttpResponseMessage> ExecuteWebRequestAsync(
            HttpMethod method,
            string queryString,
            string body,
            Dictionary<string, List<string>> customHeaders,
            string? contentType = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));
    }

    private sealed class InMemoryMetadataHarness : IDisposable
    {
        public FakeSdkClient Sdk { get; } = new();
        public FakeWebApi WebApi { get; } = new();
        public List<OptionSetMetadata> GlobalChoices { get; } = [];
        public List<EntityMetadata> Entities { get; } = [];
        public Dictionary<(string Entity, string Attr), AttributeMetadata> Attributes { get; } = new();
        public List<OrganizationRequest> ExecutedRequests { get; } = [];
        public int BaseLcid { get; set; } = 1033;

        public InMemoryMetadataHarness()
        {
            Sdk.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe)
                {
                    if (string.Equals(qe.EntityName, "organization", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = BaseLcid }]);

                    if (string.Equals(qe.EntityName, "solution", StringComparison.OrdinalIgnoreCase))
                    {
                        var pubId = Guid.NewGuid();
                        return new EntityCollection([
                            new Entity("solution", Guid.NewGuid())
                            {
                                ["uniquename"] = "DevKit",
                                ["friendlyname"] = "DevKit Solution",
                                ["ismanaged"] = false,
                                ["publisherid"] = new EntityReference("publisher", pubId)
                            }
                        ]);
                    }

                    if (string.Equals(qe.EntityName, "publisher", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([
                            new Entity("publisher", Guid.NewGuid())
                            {
                                ["customizationprefix"] = "dev",
                                ["customizationoptionvalueprefix"] = 10000
                            }
                        ]);
                    }
                }
                return new EntityCollection();
            };

            Sdk.OnExecute = HandleExecute;
        }

        public ConnectionBundle CreateBundle(bool dryRun = false, bool includeWebApi = true)
        {
            var connInfo = A.Fake<IMcpConnectionInfo>();
            A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
            return new ConnectionBundle(
                "default",
                Sdk.Client,
                dryRun,
                null,
                Sdk.Client,
                Sdk.Client,
                connInfo,
                includeWebApi ? WebApi : null,
                null,
                bypassElicitation: true);
        }

        public ManageChoiceTool CreateChoiceTool(bool dryRun = false)
            => new(Sdk.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun, bypassElicitation: true));

        private OrganizationResponse HandleExecute(OrganizationRequest request)
        {
            ExecutedRequests.Add(request);

            switch (request)
            {
                case RetrieveAllOptionSetsRequest:
                    return new RetrieveAllOptionSetsResponse
                    {
                        Results = { ["OptionSetMetadata"] = GlobalChoices.Cast<OptionSetMetadataBase>().ToArray() }
                    };

                case RetrieveOptionSetRequest r:
                {
                    Assert.IsTrue(r.RetrieveAsIfPublished);
                    var found = GlobalChoices.FirstOrDefault(g =>
                        string.Equals(g.Name, r.Name, StringComparison.OrdinalIgnoreCase));
                    return new RetrieveOptionSetResponse
                    {
                        Results = { ["OptionSetMetadata"] = found }
                    };
                }

                case RetrieveAllEntitiesRequest:
                    return new RetrieveAllEntitiesResponse
                    {
                        Results = { ["EntityMetadata"] = Entities.ToArray() }
                    };

                case RetrieveEntityRequest r:
                {
                    var found = Entities.FirstOrDefault(e =>
                        string.Equals(e.LogicalName, r.LogicalName, StringComparison.OrdinalIgnoreCase));
                    if (found == null)
                        throw new InvalidOperationException($"Entity '{r.LogicalName}' not found.");
                    return new RetrieveEntityResponse
                    {
                        Results = { ["EntityMetadata"] = found }
                    };
                }

                case RetrieveAttributeRequest r:
                {
                    Attributes.TryGetValue((r.EntityLogicalName.ToLowerInvariant(), r.LogicalName.ToLowerInvariant()), out var attr);
                    return new RetrieveAttributeResponse
                    {
                        Results = { ["AttributeMetadata"] = attr }
                    };
                }

                case UpdateStateValueRequest r:
                {
                    if (Attributes.TryGetValue((r.EntityLogicalName.ToLowerInvariant(), r.AttributeLogicalName.ToLowerInvariant()), out var attr) &&
                        attr is StateAttributeMetadata stateAttr)
                    {
                        var opt = stateAttr.OptionSet.Options.FirstOrDefault(o => o.Value == r.Value);
                        if (opt != null)
                        {
                            if (r.Label != null) MergeLabelInto(opt.Label, r.Label, r.MergeLabels);
                            if (r.Description != null)
                            {
                                opt.Description ??= new Label();
                                MergeLabelInto(opt.Description, r.Description, r.MergeLabels);
                            }
                            if (r.DefaultStatusCode.HasValue && opt is StateOptionMetadata som)
                                som.DefaultStatus = r.DefaultStatusCode.Value;
                        }
                    }
                    return new OrganizationResponse();
                }

                case UpdateOptionValueRequest r:
                {
                    var optSet = ResolveTargetOptionSet(r.OptionSetName, r.EntityLogicalName, r.AttributeLogicalName);
                    var opt = optSet?.Options.FirstOrDefault(o => o.Value == r.Value);
                    if (opt != null)
                    {
                        if (r.Label != null) MergeLabelInto(opt.Label, r.Label, r.MergeLabels);
                        if (r.Description != null)
                        {
                            opt.Description ??= new Label();
                            MergeLabelInto(opt.Description, r.Description, r.MergeLabels);
                        }
                    }
                    return new OrganizationResponse();
                }

                case OrderOptionRequest r:
                {
                    var optSet = ResolveTargetOptionSet(r.OptionSetName, r.EntityLogicalName, r.AttributeLogicalName);
                    if (optSet != null && r.Values != null)
                    {
                        var map = optSet.Options.Where(o => o.Value.HasValue).ToDictionary(o => o.Value!.Value, o => o);
                        var reordered = r.Values.Select(v => map[v]).ToList();
                        optSet.Options.Clear();
                        foreach (var item in reordered) optSet.Options.Add(item);
                    }
                    return new OrganizationResponse();
                }

                case PublishXmlRequest:
                    return new PublishXmlResponse();

                default:
                    return new OrganizationResponse();
            }
        }

        private OptionSetMetadata? ResolveTargetOptionSet(string? optionSetName, string? entityLogicalName, string? attributeLogicalName)
        {
            if (!string.IsNullOrWhiteSpace(optionSetName))
                return GlobalChoices.FirstOrDefault(g => string.Equals(g.Name, optionSetName, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(entityLogicalName) && !string.IsNullOrWhiteSpace(attributeLogicalName) &&
                Attributes.TryGetValue((entityLogicalName.ToLowerInvariant(), attributeLogicalName.ToLowerInvariant()), out var attr))
            {
                return attr switch
                {
                    PicklistAttributeMetadata p => p.OptionSet,
                    MultiSelectPicklistAttributeMetadata mp => mp.OptionSet,
                    _ => null
                };
            }
            return null;
        }

        public void Dispose() => Sdk.Dispose();
    }

    private static void MergeLabelInto(Label target, Label incoming, bool merge)
    {
        if (!merge)
            target.LocalizedLabels.Clear();

        foreach (var loc in incoming.LocalizedLabels)
        {
            var existing = target.LocalizedLabels.FirstOrDefault(l => l.LanguageCode == loc.LanguageCode);
            if (existing != null)
                existing.Label = loc.Label;
            else
                target.LocalizedLabels.Add(new LocalizedLabel(loc.Label, loc.LanguageCode));

            if (target.UserLocalizedLabel == null || target.UserLocalizedLabel.LanguageCode == loc.LanguageCode)
                target.UserLocalizedLabel = new LocalizedLabel(loc.Label, loc.LanguageCode);
        }
    }

    private static Label MultiLabel(params (int Lcid, string Text)[] entries)
    {
        var lbl = new Label();
        foreach (var (lcid, text) in entries)
            lbl.LocalizedLabels.Add(new LocalizedLabel(text, lcid));
        if (entries.Length > 0)
            lbl.UserLocalizedLabel = new LocalizedLabel(entries[0].Text, entries[0].Lcid);
        return lbl;
    }

    private static EntityMetadata MakeEntity(string logicalName, string displayName, Guid? dataProviderId = null)
    {
        var em = new EntityMetadata
        {
            LogicalName = logicalName,
            SchemaName = logicalName,
            DisplayName = MultiLabel((1033, displayName))
        };
        if (dataProviderId.HasValue)
            em.DataProviderId = dataProviderId.Value;
        return em;
    }

    private static JsonElement Struct(CallToolResult r)
        => JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult r)
        => string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static McpPayload Payload(string json)
        => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    // =========================================================================
    // L225.2 / L247.1: update_state_labels
    // =========================================================================

    [TestMethod]
    public void L225_2_L247_1_UpdateStateLabels_UpdatesByValueAndLcid_PreservesColumnDisplayNameAndOmitsOptionSetAndDefaultStatus()
    {
        using var harness = new InMemoryMetadataHarness();
        harness.Entities.Add(MakeEntity("account", "Account"));

        var stateAttr = new StateAttributeMetadata
        {
            LogicalName = "statecode",
            DisplayName = MultiLabel((1033, "Status")),
            OptionSet = new OptionSetMetadata
            {
                Name = "account_statecode",
                IsGlobal = false,
                OptionSetType = OptionSetType.State
            }
        };
        stateAttr.OptionSet.Options.Add(new StateOptionMetadata
        {
            Value = 0,
            DefaultStatus = 1,
            Label = MultiLabel((1033, "Active"), (1066, "Hoạt động"))
        });
        stateAttr.OptionSet.Options.Add(new StateOptionMetadata
        {
            Value = 1,
            DefaultStatus = 2,
            Label = MultiLabel((1033, "Inactive"), (1066, "Không hoạt động"))
        });
        harness.Attributes[("account", "statecode")] = stateAttr;

        var bundle = harness.CreateBundle();
        var result = ChoiceExtendedOperations.RunUpdateStateLabels(
            bundle,
            "account",
            "statecode",
            null,
            Payload("""
            {
              "state_labels": [
                { "value": 0, "label": "Open", "lcid": 1033 },
                { "value": 0, "label": "Đang mở", "lcid": 1066 }
              ]
            }
            """),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));

        var stateReqs = harness.ExecutedRequests.OfType<UpdateStateValueRequest>().ToList();
        Assert.AreEqual(2, stateReqs.Count);
        foreach (var req in stateReqs)
        {
            Assert.AreEqual("account", req.EntityLogicalName);
            Assert.AreEqual("statecode", req.AttributeLogicalName);
            Assert.AreEqual(0, req.Value);
            Assert.IsTrue(req.MergeLabels);
            Assert.IsNull(req.OptionSetName, "OptionSetName must not be set on UpdateStateValueRequest.");
            Assert.IsNull(req.DefaultStatusCode, "DefaultStatusCode must not be set unless explicitly requested.");
            Assert.IsFalse(req.Parameters.Contains("DefaultStatusCode"));
        }

        // Column DisplayName must never be mutated (no UpdateAttributeRequest)
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateAttributeRequest>().Count());
        Assert.AreEqual("Status", stateAttr.DisplayName.UserLocalizedLabel.Label);

        // Verify readback of updated labels and untouched state 1
        Assert.AreEqual("Open", ChoiceExtendedOperations.GetLabelForLcid(stateAttr.OptionSet.Options[0].Label, 1033));
        Assert.AreEqual("Đang mở", ChoiceExtendedOperations.GetLabelForLcid(stateAttr.OptionSet.Options[0].Label, 1066));
        Assert.AreEqual("Inactive", ChoiceExtendedOperations.GetLabelForLcid(stateAttr.OptionSet.Options[1].Label, 1033));
        Assert.AreEqual("Không hoạt động", ChoiceExtendedOperations.GetLabelForLcid(stateAttr.OptionSet.Options[1].Label, 1066));

        var json = Struct(result);
        Assert.AreEqual("updated", json.GetProperty("status").GetString());
        Assert.AreEqual(2, json.GetProperty("updated_count").GetInt32());
    }

    [TestMethod]
    public void L225_2_L247_1_UpdateStateLabels_RejectsNonStatecodeAttribute_AndInvalidStateValue()
    {
        using var harness = new InMemoryMetadataHarness();
        harness.Entities.Add(MakeEntity("account", "Account"));
        var stateAttr = new StateAttributeMetadata
        {
            LogicalName = "statecode",
            OptionSet = new OptionSetMetadata { OptionSetType = OptionSetType.State }
        };
        stateAttr.OptionSet.Options.Add(new StateOptionMetadata { Value = 0, Label = MultiLabel((1033, "Active")) });
        harness.Attributes[("account", "statecode")] = stateAttr;

        var bundle = harness.CreateBundle();

        var wrongAttr = ChoiceExtendedOperations.RunUpdateStateLabels(
            bundle, "account", "statuscode", null,
            Payload("""{ "state_labels": [{ "value": 0, "label": "Open" }] }"""),
            CancellationToken.None);
        Assert.IsTrue(wrongAttr.IsError == true);
        StringAssert.Contains(Text(wrongAttr), "only supports 'statecode'");

        var badVal = ChoiceExtendedOperations.RunUpdateStateLabels(
            bundle, "account", "statecode", null,
            Payload("""{ "state_labels": [{ "value": 99, "label": "Ghost" }] }"""),
            CancellationToken.None);
        Assert.IsTrue(badVal.IsError == true);
        StringAssert.Contains(Text(badVal), "State value '99' does not exist");

        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateStateValueRequest>().Count());
    }

    [TestMethod]
    public void L225_2_L247_1_UpdateStateLabels_DryRun_ZeroWrites()
    {
        using var harness = new InMemoryMetadataHarness();
        harness.Entities.Add(MakeEntity("account", "Account"));
        var stateAttr = new StateAttributeMetadata
        {
            LogicalName = "statecode",
            OptionSet = new OptionSetMetadata { OptionSetType = OptionSetType.State }
        };
        stateAttr.OptionSet.Options.Add(new StateOptionMetadata { Value = 0, Label = MultiLabel((1033, "Active")) });
        harness.Attributes[("account", "statecode")] = stateAttr;

        var bundle = harness.CreateBundle(dryRun: true);
        var result = ChoiceExtendedOperations.RunUpdateStateLabels(
            bundle, "account", "statecode", null,
            Payload("""{ "state_labels": [{ "value": 0, "label": "Open" }] }"""),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("not_executed", Struct(result).GetProperty("status").GetString());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateStateValueRequest>().Count());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<PublishXmlRequest>().Count());
    }

    // =========================================================================
    // L226.5 / L247.2: update_external_values (Global & Local/Virtual Table)
    // =========================================================================

    [TestMethod]
    public void L226_5_L247_2_UpdateExternalValues_GlobalChoice_PostsWebApiAndReadsBackMetadata()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_tier",
            DisplayName = MultiLabel((1033, "Tier")),
            IsGlobal = true,
            OptionSetType = OptionSetType.Picklist
        };
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "Gold")), 100000000));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "Silver")), 100000001));
        harness.GlobalChoices.Add(globalChoice);

        harness.WebApi.Handler = call =>
        {
            var body = JsonNode.Parse(call.Body!)!.AsObject();
            var val = body["Value"]!.GetValue<int>();
            var extVal = body["ExternalValue"]!.GetValue<string>();
            var opt = globalChoice.Options.First(o => o.Value == val);
            opt.ExternalValue = extVal;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };

        var bundle = harness.CreateBundle();
        var result = ChoiceExtendedOperations.RunUpdateExternalValues(
            bundle,
            "choice",
            null,
            "dev_tier",
            null,
            Payload("""
            {
              "external_values": [
                { "value": 100000000, "external_value": "EXT_GOLD" }
              ]
            }
            """),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(1, harness.WebApi.Calls.Count);
        var webCall = harness.WebApi.Calls[0];
        Assert.AreEqual(HttpMethod.Post, webCall.Method);
        Assert.AreEqual("UpdateOptionValue", webCall.QueryString);

        var sentBody = JsonNode.Parse(webCall.Body!)!.AsObject();
        Assert.AreEqual("dev_tier", sentBody["OptionSetName"]!.GetValue<string>());
        Assert.AreEqual(100000000, sentBody["Value"]!.GetValue<int>());
        Assert.AreEqual("EXT_GOLD", sentBody["ExternalValue"]!.GetValue<string>());
        Assert.IsTrue(sentBody["MergeLabels"]!.GetValue<bool>());
        Assert.IsNull(sentBody["Label"], "Label must not be sent when updating ExternalValue.");

        var json = Struct(result);
        Assert.AreEqual("updated", json.GetProperty("status").GetString());
        Assert.AreEqual("global", json.GetProperty("scope").GetString());
        Assert.AreEqual("EXT_GOLD", json.GetProperty("options")[0].GetProperty("external_value").GetString());
        Assert.AreEqual("Gold", json.GetProperty("options")[0].GetProperty("label").GetString());

        // Detail readback via ManageChoiceTool also exposes externalValue
        var detail = harness.CreateChoiceTool().manage_choice(action: "detail", optionset_name: "dev_tier");
        Assert.IsFalse(detail.IsError == true, Text(detail));
        Assert.AreEqual("EXT_GOLD", Struct(detail).GetProperty("options")[0].GetProperty("externalValue").GetString());
    }

    [TestMethod]
    public void L226_5_L247_2_UpdateExternalValues_LocalAndVirtualTablePicklist_PostsWebApiAndReadsBackMetadata()
    {
        using var harness = new InMemoryMetadataHarness();
        harness.Entities.Add(MakeEntity("dev_vorder", "Virtual Order", dataProviderId: Guid.NewGuid()));

        var localPicklist = new PicklistAttributeMetadata
        {
            LogicalName = "dev_priority",
            DisplayName = MultiLabel((1033, "Priority")),
            OptionSet = new OptionSetMetadata
            {
                Name = "dev_vorder_dev_priority",
                IsGlobal = false,
                OptionSetType = OptionSetType.Picklist
            }
        };
        localPicklist.OptionSet.Options.Add(new OptionMetadata(MultiLabel((1033, "Low")), 1));
        localPicklist.OptionSet.Options.Add(new OptionMetadata(MultiLabel((1033, "High")), 2));
        harness.Attributes[("dev_vorder", "dev_priority")] = localPicklist;

        harness.WebApi.Handler = call =>
        {
            var body = JsonNode.Parse(call.Body!)!.AsObject();
            var val = body["Value"]!.GetValue<int>();
            var extVal = body["ExternalValue"]!.GetValue<string>();
            var opt = localPicklist.OptionSet.Options.First(o => o.Value == val);
            opt.ExternalValue = extVal;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };

        var bundle = harness.CreateBundle();
        var result = ChoiceExtendedOperations.RunUpdateExternalValues(
            bundle,
            "column",
            "dev_vorder",
            "dev_priority",
            null,
            Payload("""
            {
              "external_values": [
                { "value": 2, "external_value": "P_HIGH" }
              ]
            }
            """),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(1, harness.WebApi.Calls.Count);
        var sentBody = JsonNode.Parse(harness.WebApi.Calls[0].Body!)!.AsObject();
        Assert.AreEqual("dev_vorder", sentBody["EntityLogicalName"]!.GetValue<string>());
        Assert.AreEqual("dev_priority", sentBody["AttributeLogicalName"]!.GetValue<string>());
        Assert.IsNull(sentBody["OptionSetName"]);
        Assert.AreEqual(2, sentBody["Value"]!.GetValue<int>());
        Assert.AreEqual("P_HIGH", sentBody["ExternalValue"]!.GetValue<string>());

        var json = Struct(result);
        Assert.AreEqual("updated", json.GetProperty("status").GetString());
        Assert.AreEqual("local", json.GetProperty("scope").GetString());
        Assert.IsTrue(json.GetProperty("is_virtual_table").GetBoolean());
        Assert.AreEqual("P_HIGH", json.GetProperty("options")[1].GetProperty("external_value").GetString());
        Assert.AreEqual("High", json.GetProperty("options")[1].GetProperty("label").GetString());
    }

    [TestMethod]
    public void L226_5_L247_2_UpdateExternalValues_DryRun_ZeroWrites()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_tier",
            DisplayName = MultiLabel((1033, "Tier")),
            IsGlobal = true
        };
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "Gold")), 100000000));
        harness.GlobalChoices.Add(globalChoice);

        var bundle = harness.CreateBundle(dryRun: true);
        var result = ChoiceExtendedOperations.RunUpdateExternalValues(
            bundle, "choice", null, "dev_tier", null,
            Payload("""{ "external_values": [{ "value": 100000000, "external_value": "EXT_GOLD" }] }"""),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("not_executed", Struct(result).GetProperty("status").GetString());
        Assert.AreEqual(0, harness.WebApi.Calls.Count);
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<PublishXmlRequest>().Count());
    }

    // =========================================================================
    // L246.1: reorder (Global Choice & Local Picklist; blocks Status / State)
    // =========================================================================

    [TestMethod]
    public void L246_1_Reorder_GlobalChoice_ExecutesOrderOptionRequestAndVerifiesOrder()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_stage",
            DisplayName = MultiLabel((1033, "Stage")),
            IsGlobal = true
        };
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "First")), 10));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "Second")), 20));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "Third")), 30));
        harness.GlobalChoices.Add(globalChoice);

        var bundle = harness.CreateBundle();
        var result = ChoiceExtendedOperations.RunReorder(
            bundle, "choice", null, "dev_stage", null,
            Payload("""{ "option_order": [30, 10, 20] }"""),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var orderReqs = harness.ExecutedRequests.OfType<OrderOptionRequest>().ToList();
        Assert.AreEqual(1, orderReqs.Count);
        Assert.AreEqual("dev_stage", orderReqs[0].OptionSetName);
        Assert.IsNull(orderReqs[0].EntityLogicalName);
        Assert.IsNull(orderReqs[0].AttributeLogicalName);
        CollectionAssert.AreEqual(new[] { 30, 10, 20 }, orderReqs[0].Values);

        var json = Struct(result);
        Assert.AreEqual("reordered", json.GetProperty("status").GetString());
        CollectionAssert.AreEqual(
            new[] { 10, 20, 30 },
            json.GetProperty("previous_order").EnumerateArray().Select(e => e.GetInt32()).ToArray());
        CollectionAssert.AreEqual(
            new[] { 30, 10, 20 },
            json.GetProperty("order").EnumerateArray().Select(e => e.GetInt32()).ToArray());
    }

    [TestMethod]
    public void L246_1_Reorder_LocalPicklist_ExecutesOrderOptionRequestAndVerifiesOrder()
    {
        using var harness = new InMemoryMetadataHarness();
        harness.Entities.Add(MakeEntity("account", "Account"));
        var localPicklist = new PicklistAttributeMetadata
        {
            LogicalName = "dev_rank",
            DisplayName = MultiLabel((1033, "Rank")),
            OptionSet = new OptionSetMetadata { Name = "account_dev_rank", IsGlobal = false }
        };
        localPicklist.OptionSet.Options.Add(new OptionMetadata(MultiLabel((1033, "Bronze")), 1));
        localPicklist.OptionSet.Options.Add(new OptionMetadata(MultiLabel((1033, "Silver")), 2));
        localPicklist.OptionSet.Options.Add(new OptionMetadata(MultiLabel((1033, "Gold")), 3));
        harness.Attributes[("account", "dev_rank")] = localPicklist;

        var bundle = harness.CreateBundle();
        var result = ChoiceExtendedOperations.RunReorder(
            bundle, "column", "account", "dev_rank", null,
            Payload("""{ "option_order": [2, 3, 1] }"""),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var orderReqs = harness.ExecutedRequests.OfType<OrderOptionRequest>().ToList();
        Assert.AreEqual(1, orderReqs.Count);
        Assert.IsNull(orderReqs[0].OptionSetName);
        Assert.AreEqual("account", orderReqs[0].EntityLogicalName);
        Assert.AreEqual("dev_rank", orderReqs[0].AttributeLogicalName);
        CollectionAssert.AreEqual(new[] { 2, 3, 1 }, orderReqs[0].Values);

        var json = Struct(result);
        Assert.AreEqual("reordered", json.GetProperty("status").GetString());
        Assert.AreEqual("local", json.GetProperty("scope").GetString());
        CollectionAssert.AreEqual(
            new[] { 2, 3, 1 },
            json.GetProperty("order").EnumerateArray().Select(e => e.GetInt32()).ToArray());
    }

    [TestMethod]
    public void L246_1_Reorder_ValidatesExactPermutation_RejectsMissingExtraAndDuplicate()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_stage",
            DisplayName = MultiLabel((1033, "Stage")),
            IsGlobal = true
        };
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "First")), 10));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "Second")), 20));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "Third")), 30));
        harness.GlobalChoices.Add(globalChoice);

        var bundle = harness.CreateBundle();

        var dupResult = ChoiceExtendedOperations.RunReorder(
            bundle, "choice", null, "dev_stage", null,
            Payload("""{ "option_order": [10, 10, 20] }"""),
            CancellationToken.None);
        Assert.IsTrue(dupResult.IsError == true);
        StringAssert.Contains(Text(dupResult), "Duplicate option value");

        var missingResult = ChoiceExtendedOperations.RunReorder(
            bundle, "choice", null, "dev_stage", null,
            Payload("""{ "option_order": [10, 20] }"""),
            CancellationToken.None);
        Assert.IsTrue(missingResult.IsError == true);
        StringAssert.Contains(Text(missingResult), "missing value(s): [30]");

        var extraResult = ChoiceExtendedOperations.RunReorder(
            bundle, "choice", null, "dev_stage", null,
            Payload("""{ "option_order": [10, 20, 30, 99] }"""),
            CancellationToken.None);
        Assert.IsTrue(extraResult.IsError == true);
        StringAssert.Contains(Text(extraResult), "unknown/extra value(s): [99]");

        Assert.AreEqual(0, harness.ExecutedRequests.OfType<OrderOptionRequest>().Count());
    }

    [TestMethod]
    public void L246_1_Reorder_StrictlyBlocksStatusAndStateColumns()
    {
        using var harness = new InMemoryMetadataHarness();
        harness.Entities.Add(MakeEntity("account", "Account"));
        harness.Attributes[("account", "custom_status_like")] = new StatusAttributeMetadata
        {
            LogicalName = "custom_status_like",
            OptionSet = new OptionSetMetadata { OptionSetType = OptionSetType.Status }
        };
        harness.Attributes[("account", "custom_state_like")] = new StateAttributeMetadata
        {
            LogicalName = "custom_state_like",
            OptionSet = new OptionSetMetadata { OptionSetType = OptionSetType.State }
        };

        var bundle = harness.CreateBundle();

        foreach (var attrName in new[] { "statuscode", "statecode", "custom_status_like", "custom_state_like" })
        {
            var res = ChoiceExtendedOperations.RunReorder(
                bundle, "column", "account", attrName, null,
                Payload("""{ "option_order": [1, 2] }"""),
                CancellationToken.None);

            Assert.IsTrue(res.IsError == true, $"Expected error blocking reorder of '{attrName}'.");
            StringAssert.Contains(Text(res), "unsupported_status_reorder");
        }

        Assert.AreEqual(0, harness.ExecutedRequests.OfType<OrderOptionRequest>().Count());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateStateValueRequest>().Count());
    }

    [TestMethod]
    public void L246_1_Reorder_DryRun_ZeroWrites()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_stage",
            DisplayName = MultiLabel((1033, "Stage")),
            IsGlobal = true
        };
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "First")), 10));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "Second")), 20));
        harness.GlobalChoices.Add(globalChoice);

        var bundle = harness.CreateBundle(dryRun: true);
        var result = ChoiceExtendedOperations.RunReorder(
            bundle, "choice", null, "dev_stage", null,
            Payload("""{ "option_order": [20, 10] }"""),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("not_executed", Struct(result).GetProperty("status").GetString());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<OrderOptionRequest>().Count());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<PublishXmlRequest>().Count());
    }

    // =========================================================================
    // L247.3: update_option_descriptions (Global Choice per-option Description)
    // =========================================================================

    [TestMethod]
    public void L247_3_UpdateOptionDescriptions_UpdatesPerOptionByValue_PreservesChoiceDescriptionAndOtherLcidLabels()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_category",
            DisplayName = MultiLabel((1033, "Category")),
            Description = MultiLabel((1033, "Choice-level description")),
            IsGlobal = true
        };
        globalChoice.Options.Add(new OptionMetadata
        {
            Value = 10,
            Label = MultiLabel((1033, "Alpha"), (1066, "Anpha")),
            Description = MultiLabel((1033, "Old option 10 desc"))
        });
        globalChoice.Options.Add(new OptionMetadata
        {
            Value = 20,
            Label = MultiLabel((1033, "Beta"), (1066, "Bêta")),
            Description = MultiLabel((1033, "Option 20 desc"))
        });
        harness.GlobalChoices.Add(globalChoice);

        var bundle = harness.CreateBundle();
        var result = ChoiceExtendedOperations.RunUpdateOptionDescriptions(
            bundle,
            "dev_category",
            null,
            Payload("""
            {
              "option_descriptions": [
                { "value": 10, "description": "New option 10 desc", "lcid": 1033 }
              ]
            }
            """),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));

        // Must NOT touch UpdateOptionSetRequest (choice-level description preserved)
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateOptionSetRequest>().Count());
        Assert.AreEqual("Choice-level description", globalChoice.Description.UserLocalizedLabel.Label);

        var updateReqs = harness.ExecutedRequests.OfType<UpdateOptionValueRequest>().ToList();
        Assert.AreEqual(1, updateReqs.Count);
        Assert.AreEqual("dev_category", updateReqs[0].OptionSetName);
        Assert.AreEqual(10, updateReqs[0].Value);
        Assert.IsTrue(updateReqs[0].MergeLabels);
        Assert.IsNull(updateReqs[0].Label, "Label must not be set when updating option description.");
        Assert.AreEqual("New option 10 desc", updateReqs[0].Description.LocalizedLabels[0].Label);
        Assert.AreEqual(1033, updateReqs[0].Description.LocalizedLabels[0].LanguageCode);

        // Verify labels in all LCIDs and option 20 description are untouched
        Assert.AreEqual("Alpha", ChoiceExtendedOperations.GetLabelForLcid(globalChoice.Options[0].Label, 1033));
        Assert.AreEqual("Anpha", ChoiceExtendedOperations.GetLabelForLcid(globalChoice.Options[0].Label, 1066));
        Assert.AreEqual("New option 10 desc", ChoiceExtendedOperations.GetLabelForLcid(globalChoice.Options[0].Description, 1033));
        Assert.AreEqual("Option 20 desc", ChoiceExtendedOperations.GetLabelForLcid(globalChoice.Options[1].Description, 1033));

        var json = Struct(result);
        Assert.AreEqual("updated", json.GetProperty("status").GetString());
        Assert.AreEqual("Choice-level description", json.GetProperty("choice_description").GetString());
    }

    [TestMethod]
    public async Task L247_3_UpdateOptionDescriptions_ViaManageChoiceToolUpdate_AndDryRun_ZeroWrites()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_category",
            DisplayName = MultiLabel((1033, "Category")),
            Description = MultiLabel((1033, "Choice-level description")),
            IsGlobal = true
        };
        globalChoice.Options.Add(new OptionMetadata
        {
            Value = 10,
            Label = MultiLabel((1033, "Alpha"), (1066, "Anpha"))
        });
        harness.GlobalChoices.Add(globalChoice);

        // Dry-run via ManageChoiceTool update
        var dryResult = await harness.CreateChoiceTool(dryRun: true).manage_choice_async(
            action: "update",
            optionset_name: "dev_category",
            option_descriptions: """[{"value":10,"description":"Updated desc","lcid":1033}]""");

        Assert.IsFalse(dryResult.IsError == true, Text(dryResult));
        Assert.AreEqual("not_executed", Struct(dryResult).GetProperty("status").GetString());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateOptionValueRequest>().Count());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateOptionSetRequest>().Count());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<PublishXmlRequest>().Count());

        // Live via ManageChoiceTool update
        var liveResult = await harness.CreateChoiceTool(dryRun: false).manage_choice_async(
            action: "update",
            optionset_name: "dev_category",
            option_descriptions: """[{"value":10,"description":"Updated desc","lcid":1033}]""");

        Assert.IsFalse(liveResult.IsError == true, Text(liveResult));
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateOptionSetRequest>().Count());
        Assert.AreEqual("Choice-level description", globalChoice.Description.UserLocalizedLabel.Label);
        Assert.AreEqual("Updated desc", ChoiceExtendedOperations.GetLabelForLcid(globalChoice.Options[0].Description, 1033));
        Assert.AreEqual("Anpha", ChoiceExtendedOperations.GetLabelForLcid(globalChoice.Options[0].Label, 1066));
    }

    // =========================================================================
    // L247.4: update_options by integer value (duplicate labels) + legacy compat
    // =========================================================================

    [TestMethod]
    public async Task L247_4_UpdateOptions_ByIntegerValue_DuplicateLabels_OnlyRenamesTargetValueAndPreservesOrder()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_dup",
            DisplayName = MultiLabel((1033, "Duplicate Labels")),
            IsGlobal = true
        };
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "A")), 10));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "A")), 20));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "C")), 30));
        harness.GlobalChoices.Add(globalChoice);

        // String value:label syntax "20:B"
        var result = await harness.CreateChoiceTool().manage_choice_async(
            action: "update",
            optionset_name: "dev_dup",
            update_options: "20:B");

        Assert.IsFalse(result.IsError == true, Text(result));

        var updateReqs = harness.ExecutedRequests.OfType<UpdateOptionValueRequest>().ToList();
        Assert.AreEqual(1, updateReqs.Count);
        Assert.AreEqual(20, updateReqs[0].Value);
        Assert.AreEqual("B", updateReqs[0].Label.LocalizedLabels[0].Label);
        Assert.IsTrue(updateReqs[0].MergeLabels);

        // Option 10 stays "A", option 20 is "B", option 30 is "C", order [10, 20, 30] preserved
        CollectionAssert.AreEqual(new[] { 10, 20, 30 }, globalChoice.Options.Select(o => o.Value!.Value).ToArray());
        Assert.AreEqual("A", globalChoice.Options[0].Label.UserLocalizedLabel.Label);
        Assert.AreEqual("B", globalChoice.Options[1].Label.UserLocalizedLabel.Label);
        Assert.AreEqual("C", globalChoice.Options[2].Label.UserLocalizedLabel.Label);

        // JSON array syntax [{"value": 10, "label": "A1"}]
        var jsonResult = await harness.CreateChoiceTool().manage_choice_async(
            action: "update",
            optionset_name: "dev_dup",
            update_options: """[{"value": 10, "label": "A1"}]""");

        Assert.IsFalse(jsonResult.IsError == true, Text(jsonResult));
        Assert.AreEqual("A1", globalChoice.Options[0].Label.UserLocalizedLabel.Label);
        Assert.AreEqual("B", globalChoice.Options[1].Label.UserLocalizedLabel.Label);
        CollectionAssert.AreEqual(new[] { 10, 20, 30 }, globalChoice.Options.Select(o => o.Value!.Value).ToArray());
    }

    [TestMethod]
    public async Task L247_4_UpdateOptions_LegacyLabelSyntax_WorksWhenUnique_AndErrorsWhenAmbiguous()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_dup",
            DisplayName = MultiLabel((1033, "Duplicate Labels")),
            IsGlobal = true
        };
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "A")), 10));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "A")), 20));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "C")), 30));
        harness.GlobalChoices.Add(globalChoice);

        // Ambiguous legacy syntax "A:B" must fail with 0 writes
        var ambiguous = await harness.CreateChoiceTool().manage_choice_async(
            action: "update",
            optionset_name: "dev_dup",
            update_options: "A:B");

        Assert.IsTrue(ambiguous.IsError == true);
        var errText = Text(ambiguous);
        StringAssert.Contains(errText, "Ambiguous option label 'A'");
        StringAssert.Contains(errText, "10");
        StringAssert.Contains(errText, "20");
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateOptionValueRequest>().Count());

        // Unique legacy syntax "C:Gamma" still works for backward compatibility
        var legacyOk = await harness.CreateChoiceTool().manage_choice_async(
            action: "update",
            optionset_name: "dev_dup",
            update_options: "C:Gamma");

        Assert.IsFalse(legacyOk.IsError == true, Text(legacyOk));
        Assert.AreEqual("Gamma", globalChoice.Options[2].Label.UserLocalizedLabel.Label);
        Assert.AreEqual("A", globalChoice.Options[0].Label.UserLocalizedLabel.Label);
        Assert.AreEqual("A", globalChoice.Options[1].Label.UserLocalizedLabel.Label);
    }

    [TestMethod]
    public async Task L247_4_UpdateOptions_ByIntegerValue_DryRun_ZeroWrites()
    {
        using var harness = new InMemoryMetadataHarness();
        var globalChoice = new OptionSetMetadata
        {
            Name = "dev_dup",
            DisplayName = MultiLabel((1033, "Duplicate Labels")),
            IsGlobal = true
        };
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "A")), 10));
        globalChoice.Options.Add(new OptionMetadata(MultiLabel((1033, "A")), 20));
        harness.GlobalChoices.Add(globalChoice);

        var dryResult = await harness.CreateChoiceTool(dryRun: true).manage_choice_async(
            action: "update",
            optionset_name: "dev_dup",
            update_options: "20:B");

        Assert.IsFalse(dryResult.IsError == true, Text(dryResult));
        Assert.AreEqual("not_executed", Struct(dryResult).GetProperty("status").GetString());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<UpdateOptionValueRequest>().Count());
        Assert.AreEqual(0, harness.ExecutedRequests.OfType<PublishXmlRequest>().Count());
    }
}
