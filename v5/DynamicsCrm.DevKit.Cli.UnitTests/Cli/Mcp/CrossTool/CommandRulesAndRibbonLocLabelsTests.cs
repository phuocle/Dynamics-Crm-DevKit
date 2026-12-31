#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
[DoNotParallelize]
public sealed class CommandRulesAndRibbonLocLabelsTests
{
    private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static JsonElement Data(CallToolResult result)
    {
        Assert.IsTrue(result.StructuredContent.HasValue, "Expected StructuredContent on CallToolResult.");
        return result.StructuredContent!.Value;
    }

    private static byte[] ZipSingleEntry(string entryName, string content)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(content);
        }
        return ms.ToArray();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Issue 1: list_rules, associate_rule, delete_rule (managed), create_rule hint
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Command_ListRules_FiltersByNameTypeAndMaxRecords()
    {
        var fake = new FakeSdkClient();
        var enableRuleId = new Guid("8cee0be2-7f1e-4051-b564-1f22a0192732");
        var displayRuleId = Guid.NewGuid();
        var otherEnableId = Guid.NewGuid();

        var seededRules = new List<Entity>
        {
            new("appactionrule", enableRuleId)
            {
                ["name"] = "Mscrm.FormStateExistingOrReadOnly",
                ["uniquename"] = "Mscrm.FormStateExistingOrReadOnly",
                ["type"] = new OptionSetValue(0),
                ["definition"] = """{"Id":"Mscrm.FormStateExistingOrReadOnly","Rules":[]}""",
                ["ismanaged"] = true
            },
            new("appactionrule", displayRuleId)
            {
                ["name"] = "Mscrm.FormStateNotCreate",
                ["uniquename"] = "Mscrm.FormStateNotCreate",
                ["type"] = new OptionSetValue(1),
                ["definition"] = """{"Id":"Mscrm.FormStateNotCreate","Rules":[]}""",
                ["ismanaged"] = true
            },
            new("appactionrule", otherEnableId)
            {
                ["name"] = "Mscrm.SelectionCountAtLeastOne",
                ["uniquename"] = "Mscrm.SelectionCountAtLeastOne",
                ["type"] = new OptionSetValue(0),
                ["definition"] = """{"Id":"Mscrm.SelectionCountAtLeastOne","Rules":[]}""",
                ["ismanaged"] = true
            }
        };

        fake.OnRetrieveMultiple = q => q is QueryExpression { EntityName: "appactionrule" }
            ? new EntityCollection(seededRules)
            : new EntityCollection();

        var tool = new ManageCommandingTool(new SingleResolver(MakeBundle(fake)));

        // Filter by name_filter + rule_type=enable
        var res = await tool.InvokeAsync(
            resource: "command",
            action: "list_rules",
            payload: new JsonObject
            {
                ["name_filter"] = "FormState",
                ["rule_type"] = "enable",
                ["max_records"] = 10
            });

        Assert.IsFalse(res.IsError == true, Text(res));
        var data = Data(res);
        Assert.AreEqual("list_rules", data.GetProperty("action").GetString());
        Assert.AreEqual(1, data.GetProperty("totalCount").GetInt32());
        var item = data.GetProperty("rules")[0];
        Assert.AreEqual(enableRuleId.ToString("D"), item.GetProperty("ruleId").GetString());
        Assert.AreEqual("Mscrm.FormStateExistingOrReadOnly", item.GetProperty("name").GetString());
        Assert.AreEqual("Mscrm.FormStateExistingOrReadOnly", item.GetProperty("uniqueName").GetString());
        Assert.AreEqual("EnableRule", item.GetProperty("type").GetString());
        StringAssert.Contains(item.GetProperty("definition").GetString()!, "Mscrm.FormStateExistingOrReadOnly");

        // Filter by rule_type=display
        var displayRes = await tool.InvokeAsync(
            resource: "command",
            action: "list_rules",
            payload: new JsonObject { ["rule_type"] = "display" });
        Assert.IsFalse(displayRes.IsError == true, Text(displayRes));
        Assert.AreEqual(1, Data(displayRes).GetProperty("totalCount").GetInt32());
        Assert.AreEqual("DisplayRule", Data(displayRes).GetProperty("rules")[0].GetProperty("type").GetString());

        // Respect max_records=1
        var limitedRes = await tool.InvokeAsync(
            resource: "command",
            action: "list_rules",
            payload: new JsonObject { ["max_records"] = 1 });
        Assert.IsFalse(limitedRes.IsError == true, Text(limitedRes));
        Assert.AreEqual(1, Data(limitedRes).GetProperty("totalCount").GetInt32());

        // Invalid rule_type returns error
        var badRes = await tool.InvokeAsync(
            resource: "command",
            action: "list_rules",
            payload: new JsonObject { ["rule_type"] = "bogus" });
        Assert.IsTrue(badRes.IsError == true);
    }

    [TestMethod]
    public async Task Command_AssociateRule_LinksOobRule_SetsClassicVisibility_PreservesOnClick_RespectsPublish_AndDeleteOnlyDisassociatesManaged()
    {
        var previousWaitScale = DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.MetadataOperationWaitHelper.WaitScalePercent;
        DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.MetadataOperationWaitHelper.WaitScalePercent = 0;
        try
        {
            var fake = new FakeSdkClient();
        var cmdId = Guid.NewGuid();
        var oobRuleId = new Guid("8cee0be2-7f1e-4051-b564-1f22a0192732");

        var cmd = new Entity("appaction", cmdId)
        {
            ["name"] = "abiz_ApproveDocument",
            ["buttonlabeltext"] = "Approve",
            ["contextvalue"] = "abiz_document",
            ["sequence"] = 10000m,
            ["visibilitytype"] = new OptionSetValue(0), // None
            ["onclickeventtype"] = new OptionSetValue(2), // JavaScript
            ["onclickeventjavascriptfunctionname"] = "UnionHub.approve"
        };
        var oobRule = new Entity("appactionrule", oobRuleId)
        {
            ["name"] = "Mscrm.FormStateExistingOrReadOnly",
            ["uniquename"] = "Mscrm.FormStateExistingOrReadOnly",
            ["type"] = new OptionSetValue(0),
            ["definition"] = """{"Id":"Mscrm.FormStateExistingOrReadOnly","Rules":[]}""",
            ["ismanaged"] = true
        };

        var links = new List<(Guid CommandId, Guid RuleId)>();
        var associateCalls = new List<AssociateRequest>();
        var disassociateCalls = new List<DisassociateRequest>();
        var deletedIds = new List<Guid>();
        var publishCalls = 0;

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression fe && fe.Query.Contains("appaction", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection(new List<Entity> { cmd });
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "appaction")
                {
                    if (qe.LinkEntities.Any(l => l.LinkToEntityName == "appaction_appactionrule_classicrules"))
                    {
                        var matched = links.Where(l => l.RuleId == oobRuleId).Select(_ => new Entity("appaction", cmdId)).ToList();
                        return new EntityCollection(matched);
                    }
                    return new EntityCollection(new List<Entity> { cmd });
                }
                if (qe.EntityName == "appactionrule")
                {
                    if (qe.LinkEntities.Any(l => l.LinkToEntityName == "appaction_appactionrule_classicrules"))
                    {
                        var matched = links.Where(l => l.CommandId == cmdId).Select(_ => oobRule).ToList();
                        return new EntityCollection(matched);
                    }
                    return new EntityCollection(new List<Entity> { oobRule });
                }
            }
            return new EntityCollection();
        };
        fake.OnUpdate = e =>
        {
            if (e.LogicalName == "appaction" && e.Id == cmdId)
            {
                foreach (var kv in e.Attributes)
                    cmd[kv.Key] = kv.Value;
            }
        };
        fake.OnDelete = (_, id) => deletedIds.Add(id);
        var docMetaId = Guid.NewGuid();
        fake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest re)
            {
                var meta = new EntityMetadata { LogicalName = re.LogicalName, MetadataId = docMetaId };
                typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, Array.Empty<AttributeMetadata>());
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = meta;
                return r;
            }
            if (req is RetrieveRequest rr && rr.Target.LogicalName == "appaction" && rr.Target.Id == cmdId)
            {
                var r = new RetrieveResponse();
                r.Results["Entity"] = cmd;
                return r;
            }
            if (req is AssociateRequest assoc)
            {
                associateCalls.Add(assoc);
                foreach (var r in assoc.RelatedEntities)
                    links.Add((assoc.Target.Id, r.Id));
                return new AssociateResponse();
            }
            if (req is DisassociateRequest disassoc)
            {
                disassociateCalls.Add(disassoc);
                foreach (var r in disassoc.RelatedEntities)
                    links.RemoveAll(l => l.CommandId == disassoc.Target.Id && l.RuleId == r.Id);
                return new DisassociateResponse();
            }
            if (req is PublishXmlRequest
                || string.Equals(req.RequestName, "PublishXml", StringComparison.OrdinalIgnoreCase)
                || (req is ExecuteAsyncRequest ear && string.Equals(ear.Request?.RequestName, "PublishXml", StringComparison.OrdinalIgnoreCase)))
            {
                publishCalls++;
                return req is ExecuteAsyncRequest ? new ExecuteAsyncResponse() : new PublishXmlResponse();
            }
            return new OrganizationResponse();
        };

        var tool = new ManageCommandingTool(new SingleResolver(MakeBundle(fake)));

        // Associate with publish=false -> links rule, sets visibilitytype=Classic(2), preserves onclick, skips publish
        var assocRes = await tool.InvokeAsync(
            resource: "command",
            action: "associate_rule",
            id: cmdId.ToString("D"),
            payload: new JsonObject
            {
                ["rule_id"] = oobRuleId.ToString("D"),
                ["publish"] = false
            });

        Assert.IsFalse(assocRes.IsError == true, Text(assocRes));
        Assert.AreEqual(1, associateCalls.Count);
        Assert.AreEqual("appaction_appactionrule_classicrules", associateCalls[0].Relationship.SchemaName);
        Assert.AreEqual(2, cmd.GetAttributeValue<OptionSetValue>("visibilitytype")?.Value, "visibilitytype must switch from None (0) to Classic (2).");
        Assert.AreEqual(2, cmd.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value, "onclickeventtype must be preserved.");
        Assert.AreEqual("UnionHub.approve", cmd.GetAttributeValue<string>("onclickeventjavascriptfunctionname"), "JS function must be preserved.");
        Assert.AreEqual(0, publishCalls, "publish=false must suppress PublishXmlRequest.");
        StringAssert.Contains(Text(assocRes), "Publish skipped (publish=false).");

        // Associate again -> idempotent no_changes
        var secondAssoc = await tool.InvokeAsync(
            resource: "command",
            action: "associate_rule",
            id: cmdId.ToString("D"),
            payload: new JsonObject { ["rule_id"] = oobRuleId.ToString("D") });
        Assert.IsFalse(secondAssoc.IsError == true, Text(secondAssoc));
        Assert.AreEqual("no_changes", Data(secondAssoc).GetProperty("status").GetString());
        Assert.AreEqual(1, associateCalls.Count);

        // delete_rule on managed OOB rule -> disassociates ONLY, does NOT delete the OOB appactionrule
        var delRes = await tool.InvokeAsync(
            resource: "command",
            action: "delete_rule",
            id: cmdId.ToString("D"),
            payload: new JsonObject { ["rule_id"] = oobRuleId.ToString("D") });

        Assert.IsFalse(delRes.IsError == true, Text(delRes));
        Assert.AreEqual(1, disassociateCalls.Count);
        Assert.AreEqual(0, deletedIds.Count, "Managed OOB appactionrule must NOT be deleted on delete_rule.");
        Assert.IsTrue(publishCalls >= 1, "Default publish=true should publish target entity.");
        }
        finally
        {
            DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.MetadataOperationWaitHelper.WaitScalePercent = previousWaitScale;
        }
    }

    [TestMethod]
    public async Task Command_CreateRule_FirstPartyRestrictionError_ReturnsActionableHint()
    {
        var fake = new FakeSdkClient();
        var cmdId = Guid.NewGuid();
        var cmd = new Entity("appaction", cmdId)
        {
            ["name"] = "abiz_SubmitDoc",
            ["contextvalue"] = "abiz_document",
            ["visibilitytype"] = new OptionSetValue(0)
        };

        fake.OnRetrieve = (entityName, id, _) => entityName == "appaction" && id == cmdId ? cmd : new Entity(entityName, id);
        fake.OnRetrieveMultiple = q =>
            (q is FetchExpression fe && fe.Query.Contains("appaction", StringComparison.OrdinalIgnoreCase)) ||
            q is QueryExpression { EntityName: "appaction" }
                ? new EntityCollection(new List<Entity> { cmd })
                : new EntityCollection();
        fake.OnCreate = _ => throw new InvalidOperationException(
            "App Action rules should define only under Microsoft First party Solutions.");

        var tool = new ManageCommandingTool(new SingleResolver(MakeBundle(fake)));
        var res = await tool.InvokeAsync(
            resource: "command",
            action: "create_rule",
            id: cmdId.ToString("D"),
            payload: new JsonObject
            {
                ["rule_name"] = "CustomRule",
                ["rule_type"] = "enable",
                ["rule_definition"] = """{"Id":"CustomRule","Rules":[]}"""
            });

        Assert.IsTrue(res.IsError == true);
        var text = Text(res);
        StringAssert.Contains(text, "Microsoft First party Solutions");
        StringAssert.Contains(text, "[Hint]");
        StringAssert.Contains(text, "list_rules");
        StringAssert.Contains(text, "associate_rule");
        StringAssert.Contains(text, "resource='ribbon'");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Issue 2: Ribbon buttons $LocLabels: resolution & name_filter matching
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task RibbonButtons_EntityRibbon_ResolvesCustomLocLabels_AndMatchesNameFilter()
    {
        var fake = new FakeSdkClient();
        const string contactRibbonXml = """
            <RibbonDefinitions>
              <RibbonDefinition>
                <UI>
                  <Ribbon>
                    <Tabs>
                      <Tab Id="Mscrm.Form.contact.MainTab">
                        <Groups>
                          <Group Id="Mscrm.Form.contact.MainTab.Save">
                            <Controls Id="Mscrm.Form.contact.MainTab.Save.Controls">
                              <FlyoutAnchor Id="devkit.contact.UnionActions.Form.FlyoutAnchor"
                                            Command="devkit.contact.UnionActions.Form.Command"
                                            Sequence="100"
                                            LabelText="$LocLabels:devkit.contact.UnionActions.Form.FlyoutAnchor.LabelText" />
                            </Controls>
                          </Group>
                        </Groups>
                      </Tab>
                    </Tabs>
                  </Ribbon>
                </UI>
                <LocLabels>
                  <LocLabel Id="devkit.contact.UnionActions.Form.FlyoutAnchor.LabelText">
                    <Titles>
                      <Title description="Thao tác công đoàn" languagecode="1066" />
                      <Title description="Union Actions" languagecode="1033" />
                    </Titles>
                  </LocLabel>
                </LocLabels>
              </RibbonDefinition>
            </RibbonDefinitions>
            """;

        var zipped = ZipSingleEntry("RibbonXml.xml", contactRibbonXml);
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression { EntityName: "organization" })
                return new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } });
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { new EntityMetadata { LogicalName = "contact" } };
                return r;
            }
            if (req is RetrieveEntityRibbonRequest)
            {
                var r = new RetrieveEntityRibbonResponse();
                r.Results["CompressedEntityXml"] = zipped;
                return r;
            }
            return new OrganizationResponse();
        };

        var tool = new ManageCommandingTool(new SingleResolver(MakeBundle(fake)));
        var res = await tool.InvokeAsync(
            resource: "ribbon",
            action: "buttons",
            entity_name: "contact",
            payload: new JsonObject
            {
                ["surface"] = "form",
                ["custom_only"] = true,
                ["name_filter"] = "Union Actions"
            });

        Assert.IsFalse(res.IsError == true, Text(res));
        var data = Data(res);
        var items = data.GetProperty("buttons")[0].GetProperty("items");
        Assert.AreEqual(1, items.GetArrayLength());
        var btn = items[0];
        Assert.AreEqual("devkit.contact.UnionActions.Form.FlyoutAnchor", btn.GetProperty("id").GetString());
        Assert.AreEqual("Union Actions", btn.GetProperty("label").GetString());
        Assert.IsTrue(btn.GetProperty("isCustom").GetBoolean());
    }

    [TestMethod]
    public async Task RibbonButtons_ApplicationRibbon_ResolvesCustomLocLabelsFromRibbonDiff_AndMatchesNameFilter()
    {
        var fake = new FakeSdkClient();
        const string appRibbonXml = """
            <RibbonDefinitions>
              <RibbonDefinition>
                <UI>
                  <Ribbon>
                    <Tabs>
                      <Tab Id="Mscrm.HomepageGrid.{!EntityLogicalName}.MainTab">
                        <Groups>
                          <Group Id="Mscrm.HomepageGrid.{!EntityLogicalName}.MainTab.Actions">
                            <Controls Id="Mscrm.HomepageGrid.{!EntityLogicalName}.MainTab.Actions.Controls">
                              <Button Id="devkit.applicationribbon.UnionHubHelp.MainGrid.Button"
                                      Command="devkit.applicationribbon.UnionHubHelp.MainGrid.Command"
                                      Sequence="100"
                                      LabelText="$LocLabels:devkit.applicationribbon.UnionHubHelp.MainGrid.Button.LabelText" />
                            </Controls>
                          </Group>
                        </Groups>
                      </Tab>
                    </Tabs>
                  </Ribbon>
                </UI>
              </RibbonDefinition>
            </RibbonDefinitions>
            """;

        const string locLabelRdx = """
            <LocLabel Id="devkit.applicationribbon.UnionHubHelp.MainGrid.Button.LabelText">
              <Titles>
                <Title description="Union Hub Help" languagecode="1033" />
              </Titles>
            </LocLabel>
            """;

        var zipped = ZipSingleEntry("ApplicationRibbon.xml", appRibbonXml);
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "organization")
                    return new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } });
                if (qe.EntityName == "ribbondiff")
                {
                    return new EntityCollection(new List<Entity>
                    {
                        new("ribbondiff", Guid.NewGuid())
                        {
                            ["difftype"] = new OptionSetValue(3),
                            ["rdx"] = locLabelRdx
                        }
                    });
                }
            }
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is RetrieveApplicationRibbonRequest)
            {
                var r = new RetrieveApplicationRibbonResponse();
                r.Results["CompressedApplicationRibbonXml"] = zipped;
                return r;
            }
            return new OrganizationResponse();
        };

        var tool = new ManageCommandingTool(new SingleResolver(MakeBundle(fake)));
        var res = await tool.InvokeAsync(
            resource: "ribbon",
            action: "buttons",
            entity_name: "applicationribbon",
            payload: new JsonObject
            {
                ["surface"] = "main_grid",
                ["custom_only"] = true,
                ["name_filter"] = "Union Hub Help"
            });

        Assert.IsFalse(res.IsError == true, Text(res));
        var data = Data(res);
        var items = data.GetProperty("buttons")[0].GetProperty("items");
        Assert.AreEqual(1, items.GetArrayLength());
        var btn = items[0];
        Assert.AreEqual("devkit.applicationribbon.UnionHubHelp.MainGrid.Button", btn.GetProperty("id").GetString());
        Assert.AreEqual("Union Hub Help", btn.GetProperty("label").GetString());
        Assert.IsTrue(btn.GetProperty("isCustom").GetBoolean());
    }

    [TestMethod]
    public void RibbonLayerReader_SelectPreferredTitle_PrefersBaseLanguageThen1033ThenFirst()
    {
        var loc = System.Xml.Linq.XElement.Parse("""
            <LocLabel Id="custom.btn.LabelText">
              <Titles>
                <Title description="Tiếng Việt" languagecode="1066" />
                <Title description="English" languagecode="1033" />
                <Title description="Français" languagecode="1036" />
              </Titles>
            </LocLabel>
            """);

        Assert.AreEqual("Tiếng Việt", RibbonLayerReader.SelectPreferredTitle(loc, preferredLcid: 1066));
        Assert.AreEqual("English", RibbonLayerReader.SelectPreferredTitle(loc, preferredLcid: 1033));
        Assert.AreEqual("English", RibbonLayerReader.SelectPreferredTitle(loc, preferredLcid: 1041));
    }
}
