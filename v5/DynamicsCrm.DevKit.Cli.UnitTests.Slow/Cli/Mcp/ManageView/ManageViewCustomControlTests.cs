#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.View;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageView
{
    [TestClass]
    public sealed class ManageViewCustomControlTests
    {
        private const string SampleLayoutXml =
            """<grid name="resultset" object="1" jump="name" select="1" icon="1" preview="1"><row name="result" id="accountid"><cell name="name" width="200" /></row></grid>""";

        [TestMethod]
        [DataRow(null, false)]
        [DataRow(true, false)]
        [DataRow(false, false)]
        [DataRow(true, true)]
        public async Task BindUpdateUnbind_PowerAppsOneGrid_WithNestedGrid_WorksEndToEnd(bool? publish, bool fail)
        {
            using var fake = new FakeSdkClient();
            void CheckOutcome(ModelContextProtocol.Protocol.CallToolResult result)
            {
                Assert.AreEqual(fail, result.IsError == true);
                var data = result.StructuredContent!.Value;
                Assert.AreEqual(fail ? "updated_publish_failed" : "updated", data.GetProperty("status").GetString());
                Assert.AreEqual(publish != false && !fail, data.GetProperty("published").GetBoolean());
            }
            int publishes = 0;
            var viewId = Guid.NewGuid();
            var nestedViewId = Guid.NewGuid();
            var currentLayout = SampleLayoutXml;

            EntityCollection ReadDraft(QueryBase q)
            {
                if (q is QueryExpression qe && qe.EntityName == "savedquery")
                {
                    return new EntityCollection([new Entity("savedquery", viewId)
                    {
                        ["name"] = "Active Accounts",
                        ["returnedtypecode"] = "account",
                        ["layoutxml"] = currentLayout,
                        ["fetchxml"] = "<fetch><entity name='account'><attribute name='name'/></entity></fetch>",
                        ["iscustomizable"] = new BooleanManagedProperty(true)
                    }]);
                }
                return new EntityCollection();
            }
            fake.OnUpdate = e =>
            {
                if (e.LogicalName == "savedquery" && e.Contains("layoutxml"))
                    currentLayout = (string)e["layoutxml"];
            };
            // Published layout stays stale throughout. Only the draft includes the previous control change.
            fake.OnRetrieveMultiple = _ => new EntityCollection();
            fake.OnExecute = req =>
            {
                if (req is RetrieveUnpublishedMultipleRequest readDraft)
                    return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = ReadDraft(readDraft.Query) } };
                if (req is RetrieveEntityRequest read) return TestMetadata.PublishedTable(read);
                if (req is PublishXmlRequest)
                {
                    publishes++;
                    if (fail) throw new InvalidOperationException("Publish fault");
                    return new PublishXmlResponse();
                }
                throw new InvalidOperationException(req.RequestName);
            };
            JsonObject Options(JsonObject options)
            {
                if (publish.HasValue) options["publish"] = publish.Value;
                return options;
            }

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));

            // 1. Dry-run bind
            var dryTool = new ManageUiTool(new SingleResolver(CreateBundle(fake, dryRun: true)));
            var dryRes = await dryTool.InvokeAsync(
                resource: "view",
                action: "bind_control",
                id: viewId.ToString("D"),
                payload: new JsonObject
                {
                    ["enable_editing"] = true,
                    ["enable_grouping"] = true,
                    ["enable_aggregation"] = true,
                    ["nested_grid"] = new JsonObject
                    {
                        ["target_entity"] = "contact",
                        ["view_id"] = nestedViewId.ToString("D"),
                        ["relationship_name"] = "contact_customer_accounts"
                    }
                });
            Assert.IsFalse(dryRes.IsError == true);
            Assert.AreEqual(SampleLayoutXml, currentLayout); // untouched on dry-run

            // 2. Live bind
            var bindRes = await tool.InvokeAsync(
                resource: "view",
                action: "bind_control",
                id: viewId.ToString("D"),
                payload: Options(new JsonObject
                {
                    ["enable_editing"] = true,
                    ["enable_grouping"] = true,
                    ["nested_grid"] = new JsonObject
                    {
                        ["target_entity"] = "contact",
                        ["view_id"] = nestedViewId.ToString("D"),
                        ["relationship_name"] = "contact_customer_accounts",
                        ["parent_entity_reference"] = "parentcustomerid"
                    }
                }));
            CheckOutcome(bindRes);
            StringAssert.Contains(currentLayout, ViewCustomControlOperations.PowerAppsOneGridName);
            StringAssert.Contains(currentLayout, "<data-set name=\"Items\"><columnsDefaultView /></data-set>");
            StringAssert.Contains(currentLayout, "<data-set name=\"ChildItems\">");
            Assert.IsFalse(currentLayout.Contains("<ChildItems>", StringComparison.Ordinal));
            StringAssert.Contains(currentLayout, "<IsUserView>false</IsUserView>");
            StringAssert.Contains(currentLayout, "<EnableViewPicker>false</EnableViewPicker>");
            StringAssert.Contains(currentLayout, "<ParentId type=\"Lookup.Simple\">parentcustomerid</ParentId>");
            StringAssert.Contains(currentLayout, "<EnableEditing type=\"Enum\" static=\"true\">yes</EnableEditing>");
            StringAssert.Contains(currentLayout, "<RelationshipName>contact_customer_accounts</RelationshipName>");

            // 3. Update control (merge without nested_grid preserves data-set:ChildItems)
            var updRes = await tool.InvokeAsync(
                resource: "view",
                action: "update_control",
                id: viewId.ToString("D"),
                payload: Options(new JsonObject
                {
                    ["enable_jump_bar"] = true,
                    ["form_factors"] = new JsonArray(0)
                }));
            CheckOutcome(updRes);
            StringAssert.Contains(currentLayout, "<EnableJumpBar type=\"Enum\" static=\"true\">yes</EnableJumpBar>");
            var phoneParams = System.Xml.Linq.XDocument.Parse(currentLayout).Root!
                .Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "0")
                .Element("parameters")!;
            Assert.AreEqual(1, phoneParams.Elements("data-set").Count(ds => (string?)ds.Attribute("name") == "Items"));
            Assert.AreEqual(1, phoneParams.Elements("data-set").Count(ds => (string?)ds.Attribute("name") == "ChildItems"));
            Assert.IsNull(phoneParams.Element("ChildItems"));

            // 3b. Update control WITH new nested_grid replaces data-set:ChildItems
            var updatedNestedViewId = Guid.NewGuid();
            var updNestedRes = await tool.InvokeAsync(
                resource: "view",
                action: "update_control",
                id: viewId.ToString("D"),
                payload: Options(new JsonObject
                {
                    ["enable_aggregation"] = true,
                    ["nested_grid"] = new JsonObject
                    {
                        ["target_entity"] = "abiz_document_detail",
                        ["view_id"] = updatedNestedViewId.ToString("D"),
                        ["relationship_name"] = "abiz_document_detail_document_id_abiz_document",
                        ["parent_entity_reference"] = "abiz_document_id"
                    },
                    ["form_factors"] = new JsonArray(0)
                }));
            CheckOutcome(updNestedRes);
            var phoneParamsAfterNested = System.Xml.Linq.XDocument.Parse(currentLayout).Root!
                .Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "0")
                .Element("parameters")!;
            Assert.IsNull(phoneParamsAfterNested.Element("ChildItems"));
            var replacedChildItems = phoneParamsAfterNested.Elements("data-set").Single(ds => (string?)ds.Attribute("name") == "ChildItems");
            Assert.AreEqual(updatedNestedViewId.ToString("B").ToUpperInvariant(), replacedChildItems.Element("ViewId")!.Value);
            Assert.AreEqual("abiz_document_detail", replacedChildItems.Element("TargetEntityType")!.Value);
            Assert.AreEqual("false", replacedChildItems.Element("IsUserView")!.Value);
            Assert.AreEqual("false", replacedChildItems.Element("EnableViewPicker")!.Value);
            Assert.AreEqual("abiz_document_detail_document_id_abiz_document", replacedChildItems.Element("RelationshipName")!.Value);
            Assert.AreEqual("Lookup.Simple", replacedChildItems.Element("ParentId")!.Attribute("type")!.Value);
            Assert.AreEqual("abiz_document_id", replacedChildItems.Element("ParentId")!.Value);

            // 4. Unbind control
            var unbindRes = await tool.InvokeAsync(
                resource: "view",
                action: "unbind_control",
                id: viewId.ToString("D"), payload: Options(new JsonObject()));
            CheckOutcome(unbindRes);
            Assert.AreEqual(publish == false ? 0 : 4, publishes);
            Assert.IsFalse(currentLayout.Contains("controlDescriptions", StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public async Task BindControl_ByEntityAndViewTypeAssociated_AndAllNewOptions_Works()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var assocViewId = Guid.NewGuid();
            var currentLayout = SampleLayoutXml;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "savedquery")
                {
                    return new EntityCollection([new Entity("savedquery", assocViewId)
                    {
                        ["name"] = "Holiday Associated View",
                        ["returnedtypecode"] = "abiz_holiday",
                        ["querytype"] = 2,
                        ["statecode"] = new OptionSetValue(0),
                        ["isdefault"] = true,
                        ["layoutxml"] = currentLayout,
                        ["fetchxml"] = "<fetch><entity name='abiz_holiday'><attribute name='name'/></entity></fetch>",
                        ["iscustomizable"] = new BooleanManagedProperty(true)
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnUpdate = e =>
            {
                if (e.LogicalName == "savedquery" && e.Contains("layoutxml"))
                    currentLayout = (string)e["layoutxml"];
            };
            fake.OnExecute = req => req is RetrieveEntityRequest read ? TestMetadata.PublishedTable(read) : req is PublishXmlRequest ? new PublishXmlResponse() : new OrganizationResponse();

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "view",
                action: "bind_control",
                entity_name: "abiz_holiday",
                payload: new JsonObject
                {
                    ["view_type"] = "associated",
                    ["enable_dropdown_color"] = true,
                    ["reflow_behavior"] = "Reflow",
                    ["navigation_types_allowed"] = "primaryOnly",
                    ["grid_customizer_control_full_name"] = "Abiz.HolidayCustomizer",
                    ["number_of_list_columns"] = 2,
                    ["date_time_format"] = "shortDateTime",
                    ["date_only_format"] = "shortDate",
                    ["enable_jump_bar"] = "auto"
                });

            Assert.IsFalse(res.IsError == true);
            StringAssert.Contains(currentLayout, "<EnableDropdownColor type=\"Enum\" static=\"true\">yes</EnableDropdownColor>");
            StringAssert.Contains(currentLayout, "<ReflowBehavior type=\"Enum\" static=\"true\">Reflow</ReflowBehavior>");
            StringAssert.Contains(currentLayout, "<NavigationTypesAllowed type=\"Enum\" static=\"true\">primaryOnly</NavigationTypesAllowed>");
            StringAssert.Contains(currentLayout, "<GridCustomizerControlFullName type=\"SingleLine.Text\" static=\"true\">Abiz.HolidayCustomizer</GridCustomizerControlFullName>");
            StringAssert.Contains(currentLayout, "<NumberOfListColumns type=\"Whole.None\" static=\"true\">2</NumberOfListColumns>");
            StringAssert.Contains(currentLayout, "<DateTimeFormat type=\"Enum\" static=\"true\">shortDateTime</DateTimeFormat>");
            StringAssert.Contains(currentLayout, "<DateOnlyFormat type=\"Enum\" static=\"true\">shortDate</DateOnlyFormat>");
            StringAssert.Contains(currentLayout, "<EnableJumpBar type=\"Enum\" static=\"true\">auto</EnableJumpBar>");
        }

        [TestMethod]
        public async Task BindControl_AmbiguousOrConflictingSelector_ReturnsError()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q => new EntityCollection([
                new Entity("savedquery", Guid.NewGuid()) { ["name"] = "View A", ["returnedtypecode"] = "account", ["querytype"] = 0 },
                new Entity("savedquery", Guid.NewGuid()) { ["name"] = "View B", ["returnedtypecode"] = "account", ["querytype"] = 0 }
            ]);

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));

            // Ambiguous without name
            var ambig = await tool.InvokeAsync(
                resource: "view",
                action: "bind_control",
                entity_name: "account",
                payload: new JsonObject { ["view_type"] = "public", ["enable_dropdown_color"] = true });
            Assert.IsTrue(ambig.IsError == true);

            // Conflicting id + name
            var conflict = await tool.InvokeAsync(
                resource: "view",
                action: "bind_control",
                id: Guid.NewGuid().ToString("D"),
                name: "Active Accounts",
                payload: new JsonObject { ["enable_dropdown_color"] = true });
            Assert.IsTrue(conflict.IsError == true);
        }

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://wu04-test.example.invalid");
            public string ConnectedOrgFriendlyName => "WU04 Test";
            public string ConnectedOrgUniqueName => "wu04test";
            public Version ConnectedOrgVersion => new(9, 2);
            public Guid TenantId => Guid.Empty;
            public string EnvironmentId => "test";
        }

        private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
        {
            public string StartupEnvId => connection.EnvId;
            public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
            public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
            public IDisposable BeginInvocation() => new Lease();
            private sealed class Lease : IDisposable { public void Dispose() { } }
        }
    }
}
